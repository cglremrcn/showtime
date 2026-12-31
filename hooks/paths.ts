import type { Kind } from '../types'

const KINDS: Record<string, Kind> = {}
const add = (kind: Kind, extensions: string) => extensions.split(' ').forEach(e => (KINDS[e] = kind))
add('video', 'mp4 mov webm mkv avi m4v')
add('sound', 'wav mp3 m4a aac ogg opus flac')
add('image', 'png jpg jpeg webp bmp gif tif tiff svg')
add('pdf', 'pdf')

const DOCUMENTS = 'doc docx ppt pptx xls xlsx csv zip'.split(' ')
const KNOWN = [...Object.keys(KINDS), ...DOCUMENTS, ...'html htm txt md json blend psd ai'.split(' ')].join('|')

/** Shown as a card even in the middle of a sentence. Source files and the like only when they stand alone. */
const ALWAYS = new Set([...Object.keys(KINDS), ...DOCUMENTS])

// Ends where a second path starts on the same line.
const CANDIDATE = /(?<![A-Za-z])[A-Za-z]:[\\/](?:(?![A-Za-z]:[\\/])[^\r\n"<>|*?`:])+/g
const KNOWN_EXTENSION = new RegExp(`^.*?\\.(?:${KNOWN})(?![A-Za-z0-9_]|\\.[A-Za-z0-9])`, 'i')
const ANY_EXTENSION = /^.*?\.[A-Za-z0-9]{1,10}(?=$|[\s,;:)\]'’]|\.(?:\s|$))/
// A line that holds paths and nothing else, each as it is or as `Short name | path`.
const PATH_LINE = /^\s*(?:[-*•]\s+)?(?:[^|]{1,60}?\s*\|\s*)?`?[A-Za-z]:[\\/][^`]*`?\s*$/
/** The short name in what stands between two paths, or before the first. */
const LABEL = /^[\s,;•*`-]*([^|]{1,60}?)\s*\|\s*`?$/

export const hasPath = (value: string) => /(?<![A-Za-z])[A-Za-z]:[\\/]/.test(value)
export const extension = (path: string): string => /\.([A-Za-z0-9]{1,10})$/.exec(path)?.[1]?.toLowerCase() ?? ''
export const kindOf = (path: string): Kind => KINDS[extension(path)] ?? 'document'
export const baseName = (path: string) => path.replace(/[\\/]+$/, '').split(/[\\/]/).pop() ?? path
export const parentFolder = (path: string) => path.replace(/[\\/]+$/, '').replace(/[\\/][^\\/]*$/, '')
export const withoutExtension = (name: string) => name.replace(/\.[A-Za-z0-9]{1,10}$/, '')

/** File names can hold spaces, so where a path ends is a guess. The likeliest reading comes first. */
const readings = (raw: string): string[] => {
  const guesses = [
    KNOWN_EXTENSION.exec(raw)?.[0],
    ANY_EXTENSION.exec(raw)?.[0],
    raw.replace(/[\s.,;:!)\]*_]+$/, ''),
    raw.split(/[\s,;)]/)[0]?.replace(/[.:!*_]+$/, ''),
  ].filter(guess => guess !== undefined && guess.length > 3) as string[]
  return [...new Set(guesses.map(guess => guess.replace(/\//g, '\\')))]
}

export type FoundPath = { readings: string[]; label: string }

/**
 * The Windows paths in a text, in order, each with its possible readings; the one that exists on disk is
 * used. Claude mentions source files all the time, so those are skipped mid-sentence unless `all` is set,
 * as it is for what the person pasted.
 */
export const findPaths = (message: string, all = false): FoundPath[] => {
  const found = new Map<string, FoundPath>()
  for (const line of message.split('\n')) {
    const alone = PATH_LINE.test(line)
    let end = 0
    for (const { 0: raw, index } of line.matchAll(CANDIDATE)) {
      const options = readings(raw)
      const first = options[0]
      const label = LABEL.exec(line.slice(end, index))?.[1]?.replace(/[*`_]/g, '').trim() ?? ''
      end = index + (first?.length ?? 0)
      if (first === undefined || found.has(first.toLowerCase())) continue
      if (!all && !alone && !ALWAYS.has(extension(first))) continue
      found.set(first.toLowerCase(), { readings: options, label })
    }
  }
  return [...found.values()]
}

/**
 * Takes the paths that became cards out of the text: a line of its own goes, and a path in a sentence
 * shrinks to the file's name.
 */
export const hidePaths = (message: string, hasCard: (options: string[]) => boolean, all = false): string => {
  const output: string[] = []
  let block: string[] | undefined
  const isCardLine = (line: string) => PATH_LINE.test(line) && findPaths(line).every(p => hasCard(p.readings))
  const trimHeading = () => {
    while (output.at(-1)?.trim() === '') output.pop()
    // "**Files:**" above a list that is gone.
    if (/^\s*\*\*[^*]{1,60}:\*\*\s*$/.test(output.at(-1) ?? '')) output.pop()
  }
  for (const line of message.split('\n')) {
    if (/^\s*```/.test(line)) {
      if (block === undefined) { block = [line]; continue }
      const inside = block.slice(1).filter(l => l.trim() !== '')
      if (inside.length > 0 && inside.every(isCardLine)) trimHeading()
      else output.push(...block, line)
      block = undefined
      continue
    }
    if (block !== undefined) { block.push(line); continue }
    if (isCardLine(line)) { trimHeading(); continue }
    output.push(line.replace(CANDIDATE, raw => {
      const options = readings(raw)
      if ((!all && !ALWAYS.has(extension(options[0] ?? ''))) || !hasCard(options)) return raw
      const read = options.find(option => raw.replace(/\//g, '\\').startsWith(option)) ?? raw
      return baseName(read) + raw.slice(read.length)
    }))
  }
  if (block !== undefined) output.push(...block)
  return output.join('\n').replace(/\n{3,}/g, '\n\n').trimEnd()
}
