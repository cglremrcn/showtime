import { atom, read, update } from 'claude-code'
import type { EngineInterface } from 'claude-code'

import type { Card } from '../types'
import { shortHash } from './build'
import { requestPreview, send, startHelper } from './helper'
import type { FilePreview } from './helper'
import { detachMarks } from './marks'
import { baseName, extension, findPaths, kindOf } from './paths'

const cards = atom({ plugin: 'showtime', key: 'cards' } as const, {}, { shape: 'card-3' })
const pasted = atom({ plugin: 'showtime', key: 'pasted' } as const, {} as Record<string, string>)

const MOST_CARDS = 80
const SOUNDS_AHEAD = 4
/** Changes when the thumbnails themselves change, so that old ones are not reused. */
const CACHE_VERSION = 4
const DAY = 86_400_000

type Place = { data: string; session: string; pid: string; id: string }
let place: Promise<Place> | undefined
/** The plugin's data folder, and this session's own inside it. */
export async function whereAmI($: EngineInterface): Promise<Place> {
  place ??= $.process.hookEnv().then(env => {
    const { CLAUDE_PLUGIN_DATA: data = '', CLAUDE_PID: pid = '0', CLAUDE_CODE_SESSION_ID: id = '' } = env
    return { data, session: `${data}\\session-${pid}`, pid, id }
  })
  return place
}

const withPreview = (card: Card, preview: FilePreview): Card => ({
  ...card, seconds: preview.seconds, colors: preview.colors, wave: preview.wave, pages: preview.pages,
  // The name can be wrong about what is inside: an .mp4 may hold nothing but sound.
  kind: preview.kind === 'video' || preview.kind === 'sound' ? preview.kind : card.kind,
  ratio: preview.colors !== '' && preview.height > 0 ? preview.width / preview.height : 0,
})

const emptyCard = (path: string, cache: string): Card => ({
  path, name: baseName(path), kind: kindOf(path), size: 0, modified: 0, seconds: 0, pages: 0, wave: [], ratio: 0, colors: '', cache, tile: 0,
  before: '',
})

async function makeCard($: EngineInterface, path: string): Promise<Card | undefined> {
  const file = await $.fs.stat(path).catch(() => undefined)
  if (file === undefined || file.kind === 'other') return undefined
  const { data } = await whereAmI($)
  const card: Card = {
    ...emptyCard(path, `${data}\\${shortHash(`${CACHE_VERSION}|${path}|${file.mtimeMs}|${file.size}`)}`), modified: file.mtimeMs,
  }
  if (file.kind === 'dir') return { ...card, kind: 'folder' }
  card.size = file.size
  if (card.kind === 'document') return card
  const known = await $.fs.read(`${card.cache}.json`).then(JSON.parse, () => undefined) as Card | undefined
  if (known !== undefined) return known
  const preview = await requestPreview(path, card.cache)
  // Without a preview the card still opens the file.
  if (preview === undefined) return card
  const full = withPreview(card, preview)
  void $.fs.write(`${card.cache}.json`, JSON.stringify(full)).catch(() => undefined)
  return full
}

const inProgress = new Map<string, Promise<Card | undefined>>()
/** A file asked for from two places at once is looked at once. */
async function cardFor($: EngineInterface, path: string): Promise<Card | undefined> {
  const work = inProgress.get(path) ?? makeCard($, path).finally(() => inProgress.delete(path))
  inProgress.set(path, work)
  return work
}

// --- earlier versions. When Claude changes a file it has shown, the new card can be compared with the old.

let keepsVersions = true
export const setKeepsVersions = (on: boolean) => { keepsVersions = on }

const copyOf = (card: Card) => `${card.cache}.kept.${extension(card.path)}`

/** `film-v2.mp4` for `film-v3.mp4`. */
export const earlierNames = (path: string): string[] => {
  const [, start, digits = '', end] = /^(.*[-_. (]v)(\d+)([^\\]*)$/i.exec(path) ?? []
  const number = Number(digits) - 1
  if (start === undefined || number < 1) return []
  return [...new Set([String(number), String(number).padStart(digits.length, '0')])].map(n => `${start}${n}${end}`)
}

async function versionBefore($: EngineInterface, card: Card, shown: Card | undefined): Promise<string> {
  if (card.ratio === 0) return ''
  // The same content written again is not a new version.
  if (shown !== undefined && shown.size === card.size && samePicture(shown.colors, card.colors)) return shown.before
  for (const file of [...(shown === undefined ? [] : [copyOf(shown)]), ...earlierNames(card.path)]) {
    if (await $.fs.exists(file).catch(() => false)) return file
  }
  return ''
}

let lastTile = 0
/** Puts cards on the screen. One with a picture gets a number, which the painter finds it by. */
async function show($: EngineInterface, fresh: Card[], keep = false) {
  if (fresh.length === 0) return
  const known = await read($, cards)
  const before = await Promise.all(fresh.map(c => versionBefore($, c, known[c.path])))
  lastTile = Math.max(lastTile, 0, ...Object.values(known).map(c => c.tile))
  const added = fresh.map((c, i) => ({ ...c, tile: c.ratio === 0 ? 0 : (lastTile++ % 2046) + 1, before: before[i] ?? '' }))
  for (const c of added) if (c.tile > 0) await send('tile', String(c.tile), `${c.cache}.tile.png`)
  await update($, cards, all => {
    const others = Object.entries(all).filter(([path]) => !added.some(c => c.path === path))
    return Object.fromEntries([...others, ...added.map(c => [c.path, c] as const)].slice(-MOST_CARDS))
  })
  if (keep && keepsVersions) for (const c of added) if (c.ratio > 0) await send('keep', c.path, copyOf(c))
}

/**
 * Makes the cards of the files a text names. A file that has not changed is left alone. `keep` is off for
 * pictures nobody will change, such as pasted ones.
 */
export async function makeCards($: EngineInterface, messages: string[], all = false, keep = true) {
  const paths = [...new Map(
    messages.flatMap(m => findPaths(m, all)).map(p => [p.readings[0]?.toLowerCase(), p] as const),
  ).values()].slice(-MOST_CARDS)
  for (let i = 0; i < paths.length; i += 4) {
    const fresh = await Promise.all(paths.slice(i, i + 4).map(async ({ readings }) => {
      const known = await read($, cards)
      for (const path of readings) {
        const file = await $.fs.stat(path).catch(() => undefined)
        if (file === undefined) continue
        return known[path]?.modified === file.mtimeMs ? undefined : cardFor($, path)
      }
      return undefined
    }))
    await show($, fresh.filter(c => c !== undefined), keep)
  }
}

/** Tries again for cards that came out without a preview because the helper was not ready. */
export async function retryCards($: EngineInterface) {
  const bare = Object.values(await read($, cards)).filter(c =>
    c.kind !== 'document' && c.kind !== 'folder' && c.ratio === 0 && c.wave.length === 0)
  const fresh = await Promise.all(bare.map(c => cardFor($, c.path)))
  await show($, fresh.filter(c => c !== undefined).filter(c => c.ratio > 0 || c.wave.length > 0), true)
}

/** A picture on its way into the message box. Its card does not wait for the file, which is written behind it. */
export async function showPasted($: EngineInterface, number: string, path: string, cache: string, preview: FilePreview) {
  const card = withPreview({ ...emptyCard(path, cache), kind: 'image', modified: await $.clock.now() }, preview)
  await show($, [card])
  await update($, pasted, all => ({ ...all, [number]: path }))
}

const PASTED = /\[Image #(\d+)\]/g
export const pastedNumbers = (message: string): string[] => [...new Set([...message.matchAll(PASTED)].map(m => m[1] ?? ''))]

// Claude Code keeps sent pictures as `images\<number>.<extension>` in the session's temporary folder.
let sentFolder: string | undefined
async function findSentFolder($: EngineInterface): Promise<string | undefined> {
  if (sentFolder !== undefined) return sentFolder
  const { id } = await whereAmI($)
  const root = `${(await $.env.get('TEMP')) ?? ''}\\claude`
  if (id === '') return undefined
  for (const entry of await $.fs.list(root).catch(() => [])) {
    const folder = `${root}\\${entry.name}\\${id}\\images`
    if (entry.kind === 'dir' && await $.fs.exists(folder).catch(() => false)) return (sentFolder = folder)
  }
  return undefined
}

/** Whether two thumbnails show the same picture, judged by their colors. */
export const samePicture = (a: string, b: string): boolean => {
  const x = Uint8Array.fromBase64(a), y = Uint8Array.fromBase64(b)
  if (x.length === 0 || x.length !== y.length) return false
  let difference = 0
  for (let i = 0; i < x.length; i++) difference += Math.abs((x[i] ?? 0) - (y[i] ?? 0))
  return difference / x.length < 8
}

const checked = new Set<string>()
/** The cards of a message the person sent: pasted pictures, marks and files. */
export async function makeOwnCards($: EngineInterface, message: string) {
  const before = await read($, pasted)
  const open = new Set(pastedNumbers(message).filter(n => before[n] === undefined || !checked.has(before[n] ?? '')))
  const folder = open.size > 0 ? await findSentFolder($) : undefined
  const sent: Record<string, string> = {}
  for (const file of folder === undefined ? [] : await $.fs.list(folder).catch(() => [])) {
    const number = /^(\d+)\.[a-z]+$/i.exec(file.name)?.[1]
    if (number !== undefined && open.has(number)) sent[number] = `${folder}\\${file.name}`
  }
  for (const [number, path] of Object.entries(sent)) {
    // The early thumbnail was a guess at what was pasted. If the picture that went out differs, it takes over.
    const guess = (await read($, cards))[before[number] ?? '']
    checked.add(path)
    if (guess === undefined || guess.ratio === 0) continue
    checked.add(guess.path)
    const real = await cardFor($, path)
    if (real === undefined || real.ratio === 0 || samePicture(guess.colors, real.colors)) delete sent[number]
  }
  if (Object.keys(sent).length > 0) await update($, pasted, all => ({ ...all, ...sent }))
  await makeCards($, [message], true)
  await makeCards($, [...Object.values(sent), ...detachMarks(message).pictures.map(p => p.path)], true, false)
}

// Sounds the helper has open. Empty again whenever it restarts.
let openSounds: string[] = []
/** Opens the sounds that are on the screen ahead of time, so that a press plays at once. */
export async function openSoundsAhead($: EngineInterface, visible: Card[]) {
  const latest = visible.filter(c => c.kind === 'sound' && c.wave.length > 0).slice(-SOUNDS_AHEAD)
  if (latest.length === 0 || !(await startHelper())) return
  for (const card of latest) {
    const version = `${card.path}|${card.modified}`
    if (openSounds.includes(version)) continue
    openSounds = [...openSounds, version].slice(-20)
    await send('load', card.path)
  }
}

/** Tells a helper that just started about every thumbnail. */
export async function teachHelper($: EngineInterface) {
  openSounds = []
  for (const card of Object.values(await read($, cards))) {
    if (card.tile > 0) await send('tile', String(card.tile), `${card.cache}.tile.png`)
  }
}

/** Deletes thumbnails after a week, kept versions after three days, and older helpers. Once a day is enough. */
export async function cleanUp($: EngineInterface, helper: string) {
  const now = await $.clock.now()
  if (now - Number(await $.store.get('cleaned').catch(() => 0)) < DAY) return
  await $.store.set('cleaned', now)
  const { data } = await whereAmI($)
  const clean = async (folder: string) => {
    for (const entry of await $.fs.list(folder)) {
      const path = `${folder}\\${entry.name}`
      const remove = () => $.fs.remove(path).catch(() => undefined)
      if (/^session-\d+$/.test(entry.name)) {
        await clean(path).catch(() => undefined)
        await remove() // Fails, as it should, while anything is left in it.
      } else if (/\.kept\.\w+$/.test(entry.name)) {
        if (now - entry.mtimeMs > 3 * DAY) await remove()
      } else if (/\.(json|png|jpg|txt|new)$/.test(entry.name) && now - entry.mtimeMs > 7 * DAY) await remove()
      // Windows refuses to delete what another session still uses.
      else if (/^sound-\d+\./.test(entry.name) || (/^showtime-.*\.exe$/.test(entry.name) && path !== helper)) await remove()
    }
  }
  if (data !== '') await clean(data)
}
