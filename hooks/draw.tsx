import { atom, read } from 'claude-code'
import type { EngineInterface } from 'claude-code'

import type { Card, SoundState } from '../types'
import { shortHash } from './build'
import { whereAmI } from './cards'
import { later } from './errands'
import { send } from './helper'
import { baseName, extension, parentFolder } from './paths'
import { clock, decimal, languageCode, text } from './text'
import { mosaic, placeholder, TILE } from './tile'

const sounds = atom({ plugin: 'showtime', key: 'sounds' } as const, {} as Record<string, SoundState>)
const speed = atom({ plugin: 'showtime', key: 'speed' } as const, 1)
const helper = atom({ plugin: 'showtime', key: 'helper' } as const, '')

const SURFACE = '#1c1c1f'
const TEXT = '#f2f2f2'
const DIM = '#9a9a9f'
const FAINT = '#5c5c63'
const ACCENT = '#ff5a00'
const BADGES: Record<string, string> = {
  pdf: '#c0392b', doc: '#2b579a', docx: '#2b579a', xls: '#1e7145', xlsx: '#1e7145', csv: '#1e7145',
  ppt: '#c2471f', pptx: '#c2471f', zip: '#8a6d1f', html: '#7a3fb0', htm: '#7a3fb0',
}
/** Bars of a waveform that share one button. */
const BARS_PER_BUTTON = 2

export type LabeledCard = Card & { label: string }
type Site = Parameters<EngineInterface['ui']['resolve']>[0]

const fileSize = (bytes: number) =>
  bytes >= 1e9 ? `${decimal((bytes / 1e9).toFixed(1))} GB`
  : bytes >= 1e6 ? `${Math.round(bytes / 1e6)} MB`
  : `${Math.max(1, Math.round(bytes / 1e3))} KB`
const shape = (ratio: number) => (ratio < 0.9 ? text().portrait : ratio > 1.15 ? text().landscape : text().square)
const shorten = (name: string, length: number) =>
  name.length <= length ? name : `${name.slice(0, length - 9)}…${name.slice(-8)}`
const details = (card: Card) =>
  card.kind === 'folder' ? text().folder
  : card.kind === 'video' && card.ratio > 0 ? `${shape(card.ratio)} ${clock(card.seconds)}`
  : card.kind === 'image' && card.seconds > 0 ? `GIF ${clock(card.seconds)}`
  : card.pages > 0 ? `PDF ${text().pages(card.pages)}`
  : fileSize(card.size)

/** Opens a file with its own program, or shows it in its folder. */
export async function openFile($: EngineInterface, path: string, inFolder = false): Promise<void> {
  const isThere = (p: string) => $.fs.exists(p).catch(() => false)
  if (!(await isThere(path))) {
    $.ui.toast(text().gone(baseName(path)))
    // A file that got another name has left its folder behind, and that is what was asked for.
    const folder = parentFolder(path)
    return inFolder && await isThere(folder) ? openFile($, folder) : undefined
  }
  // The helper brings the new window to the front; explorer.exe started from here would open it unseen.
  const exe = await read($, helper)
  const command = exe !== '' ? [exe, inFolder ? 'folder' : 'open', path]
    : ['cmd.exe', '/d', '/c', 'start', '', ...(inFolder ? ['explorer.exe', `/select,${path}`] : [path])]
  await $.process.run(command, { timeoutMs: 15_000 }).catch(() => $.ui.toast(text().failed(baseName(path))))
}

/**
 * Which pictures of a message can be put side by side. "Poster A" and "Poster B", the same first word and the
 * same shape, are a choice: `pick-1`. Otherwise two to four pictures that came together are just shown
 * together: `side`. The others get ''.
 */
export const sideBySide = (items: { label: string; kind: string; ratio: number }[]): string[] => {
  const pictures = items.filter(item => item.kind === 'image' && item.ratio > 0)
  const keys = items.map(item => {
    const words = item.label.toLowerCase().split(/[\s,_-]+/).filter(word => word !== '')
    return !pictures.includes(item) || words.length < 2 ? '' : `${words[0]} ${Math.round(Math.log(item.ratio) * 12)}`
  })
  const shared = [...new Set(keys.filter((k, i) => k !== '' && keys.indexOf(k) !== i))]
  if (shared.length > 0) return keys.map(k => (shared.includes(k) ? `pick-${shared.indexOf(k) + 1}` : ''))
  return items.map(item => (pictures.length > 1 && pictures.length < 5 && pictures.includes(item) ? 'side' : ''))
}

/** Opens a file over the terminal, with the others of its message an arrow key away. One Claude `offered` can be picked. */
export async function view(
  $: EngineInterface, { message, items, index, offered }: { message: string; items: LabeledCard[]; index: number; offered: boolean },
) {
  const path = items[index]?.path ?? ''
  if (!(await $.fs.exists(path).catch(() => false))) return openFile($, path)
  const list = `${(await whereAmI($)).data}\\list-${shortHash(message)}.txt`
  const groups = sideBySide(items).map(group => (offered ? group : group.replace('pick', 'side')))
  await $.fs.write(list, items.map((card, i) => [
    (card.kind === 'video' ? `${card.label}, ${shape(card.ratio)}` : card.label).replace(/\s+/g, ' '), card.path,
    `${card.cache}${card.kind === 'pdf' ? '.png' : '.first.jpg'}`, card.before, groups[i] ?? '',
  ].join('\t')).join('\n'))
  if (await send('view', list, String(index))) return
  const exe = await read($, helper)
  if (exe === '') return openFile($, path)
  // On its own then; it stays until the viewer is closed.
  $.process.run([exe, 'view', list, String(index), languageCode()], { timeoutMs: 600_000 }).catch(() => openFile($, path))
}

const pictures = new Map<string, string>()
async function readPicture($: EngineInterface, file: string): Promise<string> {
  const known = pictures.get(file)
  if (known !== undefined) return known
  const content = await $.fs.read(file, { as: 'bytes' }).then(b => b.base64, () => '')
  if (pictures.size > 40) pictures.clear()
  if (content !== '') pictures.set(file, content)
  return content
}

/** Thumbnails side by side. Files Claude `offered` come with details, the person's own without. */
export async function drawPictures($: EngineInterface, site: Site, items: LabeledCard[], message: string, offered = true) {
  const { Box, Button, Text, ...others } = $.ui.resolve(site)
  const Image = 'Image' in others ? others.Image : undefined
  const terminal = site.surface === 'terminal'
  const files = terminal ? [] : await Promise.all(items.map(card => readPicture($, `${card.cache}.png`)))
  // Windows Terminal gets the real picture painted over the placeholder. Others get block characters.
  const painted = terminal && await read($, helper) !== '' && (await $.env.get('WT_SESSION') ?? '') !== ''
  return (
    <Box flexDirection="row" flexWrap="wrap" columnGap={1} rowGap={1}>
      {items.map((card, i) => (
        <Button key={`picture-${i}`} label={card.label} plain onPress={() => later({ kind: 'view', message, items, index: i, offered })}>
          <Box flexDirection="column" width={TILE.columns}>
            {terminal && (painted ? placeholder : mosaic)(card.colors, card.tile).map(row => (
              <Text wrap="truncate-end">
                {row.map(run => <Text color={run.color} backgroundColor={run.background}>{run.text}</Text>)}
              </Text>
            ))}
            {!terminal && Image && files[i] && (
              <Image source={{ png: files[i] }} columns={TILE.columns} rows={TILE.rows} alt={card.label} />
            )}
            <Text color={offered ? TEXT : DIM} bold={offered} wrap="truncate-end">{card.label}</Text>
            {offered && (
              <Text color={DIM} wrap="truncate-end">
                {details(card)}
                {card.before !== '' && <Text color={ACCENT}>{` ${text().changed}`}</Text>}
              </Text>
            )}
          </Box>
        </Button>
      ))}
    </Box>
  )
}

/** Files without a picture: sounds, which play right here, and documents, which open on a press. */
export async function drawSmall($: EngineInterface, site: Site, items: LabeledCard[]) {
  const { Box, Button, Text } = $.ui.resolve(site)
  const anySound = items.some(card => card.kind === 'sound' && card.wave.length > 0)
  const states = anySound ? await read($, sounds) : {}
  const rate = anySound ? await read($, speed) : 1
  return (
    <Box flexDirection="row" flexWrap="wrap" columnGap={2} rowGap={1}>
      {items.map((card, i) => {
        if (card.kind !== 'sound' || card.wave.length === 0) {
          const type = extension(card.path) || 'file'
          return (
            <Button key={`file-${i}`} label={card.label} plain onPress={() => later({ kind: 'open', path: card.path })}>
              <Box flexDirection="column" paddingX={1} backgroundColor={SURFACE}>
                <Box flexDirection="row" gap={1}>
                  <Text color="#ffffff" backgroundColor={BADGES[type] ?? '#4a4a52'} bold>{` ${type.toUpperCase().slice(0, 6)} `}</Text>
                  <Text color={TEXT} bold>{shorten(card.name, 38)}</Text>
                </Box>
                <Text color={DIM}>{details(card)}</Text>
              </Box>
            </Button>
          )
        }
        const { position = 0, playing = false } = states[card.path] ?? {}
        const played = Math.round((position / Math.max(0.1, card.seconds)) * card.wave.length)
        const started = playing || position > 0
        const sound = (...command: string[]) => later({ kind: 'sound', command, path: card.path })
        return (
          <Box flexDirection="column" paddingX={1} backgroundColor={SURFACE}>
            <Button key={`play-${i}`} label={card.label} plain onPress={() => sound('play', card.path)}>
              <Text color={ACCENT} bold>{playing ? '▌▌' : '► '}</Text>
              <Text color={TEXT} bold>{` ${shorten(card.label, 26)}`}</Text>
            </Button>
            <Box flexDirection="row" gap={1}>
              <Box flexDirection="row">
                {Array.from({ length: Math.ceil(card.wave.length / BARS_PER_BUTTON) }, (_, b) => {
                  const first = b * BARS_PER_BUTTON
                  const bars = card.wave.slice(first, first + BARS_PER_BUTTON).map(h => String.fromCharCode(0x2580 + h)).join('')
                  const done = Math.max(0, Math.min(bars.length, played - first))
                  const seek = () => sound('seek', card.path, (first / card.wave.length).toFixed(4))
                  return (
                    <Button key={`seek-${i}-${b}`} label={bars} plain onPress={seek}>
                      <Text color={ACCENT}>{bars.slice(0, done)}</Text>
                      <Text color={started ? FAINT : DIM}>{bars.slice(done)}</Text>
                    </Button>
                  )
                })}
              </Box>
              <Text color={DIM}>{started ? `${clock(position)} / ${clock(card.seconds)}` : clock(card.seconds)}</Text>
              <Button key={`speed-${i}`} label={`${decimal(rate)}x`} plain onPress={() => later({ kind: 'sound', command: ['speed'], path: '' })}>
                <Text color={rate === 1 ? DIM : ACCENT}>{`${decimal(rate)}x`}</Text>
              </Button>
            </Box>
          </Box>
        )
      })}
    </Box>
  )
}
