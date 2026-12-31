import { atom, update } from 'claude-code'
import type { Child, EngineInterface } from 'claude-code'

import type { Mark, Pick, SoundState } from '../types'
import { markText, pickText, readMark } from './marks'

const sounds = atom({ plugin: 'showtime', key: 'sounds' } as const, {} as Record<string, SoundState>)
const speed = atom({ plugin: 'showtime', key: 'speed' } as const, 1)
const marks = atom({ plugin: 'showtime', key: 'marks' } as const, [] as Mark[])
const picks = atom({ plugin: 'showtime', key: 'picks' } as const, [] as Pick[])

/** What the helper found in a file. */
export type FilePreview = { kind: string; width: number; height: number; seconds: number; colors: string; wave: number[]; pages: number }

export const readPreview = ([kind = 'none', width, height, seconds, colors = '', wave = '', pages]: string[]): FilePreview => ({
  kind, width: Number(width) || 0, height: Number(height) || 0, seconds: Number(seconds) || 0, colors,
  wave: wave === '' ? [] : wave.split(',').map(Number), pages: Number(pages) || 0,
})

type Setup = {
  /** Command line of the helper; undefined until it is compiled. */
  command: () => Promise<string[] | undefined>
  /** After every start: the helper has to learn the thumbnails again. */
  started: () => Promise<unknown>
  /** Whether there is anything to paint. If not, a helper that ended is not started again. */
  needed: () => Promise<boolean>
  soundFailed: (path: string) => unknown
  /** The thumbnail of a picture that was just pasted. */
  pasted: (number: string, path: string, cache: string, preview: FilePreview) => unknown
}

let setup: Setup | undefined
let child: Child | undefined
let starting: Promise<boolean> | undefined
let startingSince = 0
// After an error the wait grows, but the helper always comes back in the end.
let failures = 0
let notBefore = 0
/** `gone`: the helper went to rest, or got lost, just as the request reached it. */
type Answer = FilePreview | 'gone' | undefined
/** Open requests, each with the helper it went to. */
const waiting = new Map<string, { answer: (answer: Answer) => void; to?: Child }>()
let requests = 0

// Bound to the session's own `$` when it starts. One that belongs to a hook stops working when the engine lets
// that hook go, as it does when a message leaves the screen, and would take the helper with it.
let ensureHere = async (): Promise<boolean> => false
let deliverHere = async (_fields: string[]): Promise<boolean> => false
let askHere = async (_path: string, _cache: string): Promise<Answer> => undefined

/** Says how to run the helper. It starts with the first command, so a session without files never runs it. */
export function configureHelper($: EngineInterface, how: Setup) {
  setup = how
  failures = 0
  notBefore = 0
  ensureHere = () => ensure($)
  deliverHere = fields => deliver($, fields)
  askHere = (path, cache) => askTwice($, path, cache)
}

async function listen($: EngineInterface, token: Child, how: Setup) {
  const startedAt = await $.clock.now()
  let rest = ''
  let code: number | null = null
  try {
    for (let cuts = 0; ;) {
      const askedAt = await $.clock.now()
      const piece = await $.process.read({ token }).catch(async (error: unknown) => {
        // The engine ends a read that waits for minutes; the helper is still there. Only errors that come
        // back at once, several in a row, mean it is gone.
        if (await $.clock.now() - askedAt > 1000) cuts = 0
        if (++cuts > 3) throw error
        return undefined
      })
      if (piece === undefined) continue
      cuts = 0
      if ('exit' in piece) {
        code = piece.exit.code
        break
      }
      if (piece.stream !== 'stdout' || !('text' in piece)) continue
      const lines = (rest + piece.text).split('\n')
      rest = lines.pop() ?? ''
      for (const line of lines) await handle($, line.trimEnd(), how)
    }
  } catch (error) {
    $.ui.log(`showtime: lost the helper: ${String(error)}`, { to: 'debug' })
  } finally {
    const mine = child === token
    if (mine) child = undefined
    await $.process.close({ token }).catch(() => undefined)
    const now = await $.clock.now()
    // 7 means it ended to give memory back, null that only the connection was lost. Anything else is an error:
    // 2, 8, 32 seconds, at most a minute.
    if (code !== 7) failures = now - startedAt > 60_000 ? 1 : failures + 1
    const pause = code === 7 ? 0 : Math.min(60_000, (code === null ? 50 : 500) * 4 ** failures)
    notBefore = now + pause
    for (const { answer, to } of waiting.values()) if (to === token) answer(code === 7 || code === null ? 'gone' : undefined)
    await update($, sounds, () => ({}))
    if (mine && await how.needed()) $.clock.after(pause + 10, () => startHelper())
  }
}

async function handle($: EngineInterface, line: string, how: Setup) {
  const [kind, first = '', ...fields] = line.split('\t')
  if (kind === 'preview') waiting.get(first)?.answer(readPreview(fields))
  else if (kind === 'clipboard') how.pasted(first, fields[0] ?? '', fields[1] ?? '', readPreview(fields.slice(2)))
  else if (kind === 'sound') {
    const [position, length, playing, rate] = fields
    await update($, speed, () => Number(rate) || 1)
    if (first === '') return
    const state = { position: Number(position) || 0, length: Number(length) || 0, playing: playing === '1' }
    await update($, sounds, all => ({ ...all, [first]: state }))
  } else if (kind === 'error') {
    await update($, sounds, all => ({ ...all, [first]: { position: 0, length: 0, playing: false } }))
    how.soundFailed(first)
  } else if (kind === 'mark') {
    const mark = readMark(line)
    if (mark === undefined) return
    await update($, marks, all => [...all.filter(m => m.number !== mark.number), mark].slice(-40))
    await addToMessage($, markText(mark), '\n')
  } else if (kind === 'pick') {
    const pick = { name: first, path: fields[0] ?? '' }
    await update($, picks, all => [...all.filter(p => p.name !== pick.name), pick].slice(-20))
    await addToMessage($, pickText(pick), ' ')
  }
}

/** Puts a line of its own into the message box, below what is there. */
async function addToMessage($: EngineInterface, line: string, end: string) {
  const { text: written } = await $.prompt.read()
  if (written.includes(line)) return
  await $.prompt.fill({ text: `${written === '' || written.endsWith('\n') ? '' : '\n'}${line}${end}`, mode: 'append' })
}

async function start($: EngineInterface, how: Setup): Promise<boolean> {
  try {
    const argv = await how.command()
    if (argv === undefined) return false
    const { token } = await $.process.open({ argv })
    child = token
    // It ends with the module too, and then nobody is left to hear about it.
    void listen($, token, how).catch(() => undefined)
    // Not awaited: it sends commands itself, and would wait for this start.
    void how.started().catch(() => undefined)
    return true
  } catch (error) {
    notBefore = (await $.clock.now()) + 5000
    $.ui.log(`showtime: the helper did not start: ${String(error)}`, { to: 'debug' })
    return false
  }
}

/** Starts the helper unless it runs; false when it cannot. */
export const startHelper = (): Promise<boolean> => ensureHere()

async function ensure($: EngineInterface): Promise<boolean> {
  if (child !== undefined) return true
  const now = await $.clock.now()
  // The engine can abandon a call that takes long. A start that does not end must not block the next one.
  if (starting !== undefined && now - startingSince < 10_000) return starting
  if (setup === undefined || now < notBefore) return false
  startingSince = now
  const attempt = start($, setup).finally(() => { if (starting === attempt) starting = undefined })
  starting = attempt
  return attempt
}

/** Sends a command, starting the helper for it. False means there is no helper, and the caller finds another way. */
export const send = (...fields: string[]): Promise<boolean> => deliverHere(fields)

async function deliver($: EngineInterface, fields: string[]): Promise<boolean> {
  // The second try is for a helper that was just ending.
  for (let attempt = 0; attempt < 2; attempt++) {
    if (!(await ensure($)) || child === undefined) return false
    try {
      await $.process.send({ token: child, text: `${fields.join('\t')}\n` })
      return true
    } catch (error) {
      $.ui.log(`showtime: not sent: ${String(error)}`, { to: 'debug' })
      child = undefined
    }
  }
  return false
}

async function ask($: EngineInterface, path: string, cache: string): Promise<Answer> {
  const number = String(++requests)
  const request: { answer: (answer: Answer) => void; to?: Child } = { answer: () => undefined }
  const answer = new Promise<Answer>(resolve => { request.answer = resolve })
  waiting.set(number, request)
  const timeout = $.clock.after(20_000, () => request.answer(undefined))
  if (await deliver($, ['preview', number, path, cache])) request.to = child
  else request.answer(undefined)
  const preview = await answer
  waiting.delete(number)
  timeout.cancel()
  return preview
}

async function askTwice($: EngineInterface, path: string, cache: string): Promise<Answer> {
  const first = await ask($, path, cache)
  if (first !== 'gone') return first
  const pause = notBefore - await $.clock.now()
  if (pause > 1000) return undefined
  if (pause > 0) await $.clock.sleep(pause + 20)
  return ask($, path, cache)
}

/** Has the helper make a file's thumbnail; undefined when it cannot. */
export async function requestPreview(path: string, cache: string): Promise<FilePreview | undefined> {
  const preview = await askHere(path, cache)
  return preview === undefined || preview === 'gone' || preview.kind === 'none' ? undefined : preview
}
