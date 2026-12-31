import type { Mark, Pick } from '../types'
import { decimal, text } from './text'

const percent = (v: number) => Math.round(v * 100)
const time = (seconds: number) =>
  `${Math.floor(seconds / 60)}:${decimal((Math.floor((seconds % 60) * 10) / 10).toFixed(1).padStart(4, '0'))}`

/** The helper's `mark` line; helper/Service.cs lists its fields. */
export const readMark = (line: string): Mark | undefined => {
  const fields = line.replace(/\r$/, '').split('\t')
  if (fields[0] !== 'mark' || fields.length < 11) return undefined
  const [, number, path = '', name = '', place = '-', x, y, width, height, picture = '', note = ''] = fields
  const page = place.startsWith('p') ? Number(place.slice(1)) : 0
  return {
    number: Number(number), path, name, second: page > 0 || place === '-' ? null : Number(place), page,
    spot: [Number(x), Number(y), Number(width), Number(height)], picture, note,
  }
}

/** What goes into the message box: `[Mark 3: Launch film 0:12.4] this letter is cut off`. */
export const markText = (mark: Mark) => {
  const place = mark.page > 0 ? ` ${text().page(mark.page)}` : mark.second === null ? '' : ` ${time(mark.second)}`
  return `[${text().mark(mark.number)}: ${mark.name}${place}] ${mark.note}`.trim()
}
export const pickText = (pick: Pick) => `[${text().picked}: ${pick.name}]`

const BLOCK = /\n*<(marks|picks)>\n[\s\S]*?\n<\/\1>/g

/** Adds what Claude needs to find each mark in the message: the framed picture, the file, the second, the spot. */
export const attachMarks = (message: string, marks: readonly Mark[]): string => {
  // The person may have edited the line, so the mark's number is enough, in either language.
  const mentioned = marks.filter(m => new RegExp(`(?<!\\p{L})(?:mark|[İIiı]şaret)\\s*${m.number}(?!\\d)`, 'iu').test(message))
  if (mentioned.length === 0 || message.includes('\n<marks>\n')) return message
  const lines = mentioned.map(m => {
    const [x, y, width, height] = m.spot
    const place = m.page > 0 ? `, page ${m.page}` : m.second === null ? '' : `, second ${m.second}`
    return `Mark ${m.number} | ${m.picture}\n(${m.path}${place}; ${percent(x)}-${percent(x + width)}% from the left, `
      + `${percent(y)}-${percent(y + height)}% from the top; the spot is inside the white frame)`
  })
  return `${message}\n\n<marks>\n${lines.join('\n')}\n</marks>`
}

/** Adds the path of each file the person picked; two files can carry the same short name. */
export const attachPicks = (message: string, picks: readonly Pick[]): string => {
  const mentioned = picks.filter(p => message.includes(pickText(p)))
  if (mentioned.length === 0 || message.includes('\n<picks>\n')) return message
  return `${message}\n\n<picks>\n${mentioned.map(p => `${p.name} | ${p.path}`).join('\n')}\n</picks>`
}

/** The message as the person should see it, and the pictures its marks and picks stand for. */
export const detachMarks = (message: string) => {
  const blocks = [...message.matchAll(BLOCK)].map(m => m[0]).join('\n')
  return {
    message: message.replace(BLOCK, ''),
    pictures: [...blocks.matchAll(/^(?:Mark (\d+)|([^|\n]+?)) \| (.+)$/gm)].map(m => ({ label: m[1] === undefined ? m[2] ?? '' : text().mark(m[1]), path: m[3] ?? '' })),
  }
}
