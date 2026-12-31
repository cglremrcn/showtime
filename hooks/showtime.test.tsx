import type { On } from 'claude-code'
import { expect, mock, test } from 'claude-code/testing'
import type { Engine } from 'claude-code/testing'

import { earlierNames, samePicture } from './cards'
import { sideBySide } from './draw'
import { applyProgress, finishedJobs, forecast, newJob, overdueNote, paceFactor, spinnerSuffix, untoldNote } from './estimate'
import { readPreview } from './helper'
import { attachMarks, attachPicks, detachMarks, markText, pickText, readMark } from './marks'
import { findPaths, hidePaths } from './paths'
import { text, useLanguage } from './text'
import { mosaic, placeholder, POINTS, rowBits, TILE } from './tile'

const FOLDER = 'C:\\Users\\me\\Videos\\my films'
const VIDEO = `${FOLDER}\\teaser-portrait.mp4`
const WIDE = `${FOLDER}\\teaser-landscape.mp4`
const SOUND = 'C:\\sound\\Voice over 2.mp3'
const SHEET = 'C:\\work\\Cost Sheet.xlsx'
const REPLY = `Done, have a look:\n\n**Films:**\n\`\`\`\nTeaser | ${VIDEO}\nTeaser | ${WIDE}\n${SOUND}\n\`\`\`\nThe numbers are in ${SHEET}, sheet 2.`
const first = (message: string, all = false) => findPaths(message, all).map(p => p.readings[0])

const MESSAGE = {
  plugin: 'showtime', component: 'AssistantMessage', requestId: 'message-1', surface: 'terminal',
  viewport: { columns: 180, rows: 50 }, props: { text: REPLY, isFirstOfReply: true },
} as const

const MINUTE = 60_000
const PACE = { model: 'claude-opus-5-6', effort: 'high' }
const sleep = (ms: number) => new Promise<void>(resolve => (globalThis as unknown as { setTimeout: (f: () => void, ms: number) => void }).setTimeout(resolve, ms))

// --- the pieces on their own

test('finds paths with their labels, and leaves prose and web addresses alone', () => {
  expect(first(REPLY)).toEqual([VIDEO, WIDE, SOUND, SHEET])
  expect(findPaths(REPLY)[0]?.label).toBe('Teaser')
  expect(findPaths('Poster A | C:\\w\\a.png , Poster B | C:\\w\\b 2.png').map(p => [p.label, p.readings[0]]))
    .toEqual([['Poster A', 'C:\\w\\a.png'], ['Poster B', 'C:\\w\\b 2.png']])
  expect(first('It starts at 7:11; see https://example.com/a.mp4 or drive D: for more')).toEqual([])
})

test('a source file is a card only when it stands alone, or when the person pasted it', () => {
  expect(first('The bug is in C:/code/a b/file.tsx:14, and C:\\work\\NOTES.md is stale')).toEqual([])
  expect(first('File | C:/code/a b/file.tsx\nC:\\work\\model.gltf')).toEqual(['C:\\code\\a b\\file.tsx', 'C:\\work\\model.gltf'])
  expect(first('C:\\work\\note.txt [Image #25] what about this', true)).toEqual(['C:\\work\\note.txt'])
})

test('a path that became a card leaves the text', () => {
  const every = () => true
  expect(hidePaths(REPLY, every)).toBe('Done, have a look:\n\nThe numbers are in Cost Sheet.xlsx, sheet 2.')
  expect(hidePaths(REPLY, () => false)).toBe(REPLY)
  expect(hidePaths(`Done.\n\n${VIDEO}`, every)).toBe('Done.')
  expect(hidePaths('The bug is in C:\\code\\file.tsx:14', every)).toBe('The bug is in C:\\code\\file.tsx:14')
  expect(hidePaths('see C:\\work\\note.txt please', every, true)).toBe('see note.txt please')
  const code = '```\nconst path = "C:\\\\a\\\\b.mp4"\nopen(path)\n```'
  expect(hidePaths(code, () => false)).toBe(code)
})

test('a tile spells its number, in the mosaic and in the placeholder', () => {
  const rgb = Uint8Array.from({ length: POINTS.width * POINTS.height * 3 }, (_, i) => (i * 37) % 256).toBase64()
  const ones = '▘▀▌▚▛▜▙█'
  const read = (row: string) => [...row].reduce((bits, char, x) => bits | ((ones.includes(char) ? 1 : 0) << x), 0) >>> 0
  for (const tile of [1, 6, 999, 2046]) {
    for (const draw of [mosaic, placeholder]) {
      draw(rgb, tile).forEach((row, y) => {
        const line = row.map(run => run.text).join('')
        expect(line.length).toBe(TILE.columns)
        expect(read(line)).toBe(rowBits(tile, y))
      })
    }
  }
  expect(placeholder(rgb, 7).flat().every(run => run.color === run.background)).toBe(true)
})

test('a mark is short in the message box and complete when it is sent', () => {
  const line = `mark\t3\t${VIDEO}\tTeaser, portrait\t12.4\t0.25\t0.1\t0.5\t0.2\tC:\\data\\mark-3.png\tthis letter is cut off`
  const mark = readMark(line)
  expect(mark).toMatchObject({ number: 3, second: 12.4, note: 'this letter is cut off' })
  if (mark === undefined) return
  expect(markText(mark)).toBe('[Mark 3: Teaser, portrait 0:12.4] this letter is cut off')
  const sent = attachMarks(`${markText(mark)}\nand make it slower`, [mark])
  expect(sent).toContain(`Mark 3 | C:\\data\\mark-3.png\n(${VIDEO}, second 12.4; 25-75% from the left, 10-30% from the top`)
  expect(attachMarks(sent, [mark])).toBe(sent)
  expect(attachMarks('nothing to see', [mark])).toBe('nothing to see')
  expect(detachMarks(sent)).toEqual({
    message: '[Mark 3: Teaser, portrait 0:12.4] this letter is cut off\nand make it slower',
    pictures: [{ label: 'Mark 3', path: 'C:\\data\\mark-3.png' }],
  })
  expect(readMark('sound\tx')).toBeUndefined()

  const page = readMark(line.replace('\t12.4\t', '\tp4\t'))
  if (page === undefined) return
  expect(markText(page)).toBe('[Mark 3: Teaser, portrait page 4] this letter is cut off')
  expect(attachMarks(markText(page), [page])).toContain(`(${VIDEO}, page 4; 25-75% from the left`)
})

test('a pick carries the path of the file, and travels next to marks', () => {
  const pick = { name: 'Poster B', path: 'C:\\work\\poster b.png' }
  expect(pickText(pick)).toBe('[Picked: Poster B]')
  const sent = attachPicks('[Picked: Poster B] but with a darker sky', [pick, { name: 'Poster A', path: 'C:\\work\\a.png' }])
  expect(sent).toBe('[Picked: Poster B] but with a darker sky\n\n<picks>\nPoster B | C:\\work\\poster b.png\n</picks>')
  expect(attachPicks(sent, [pick])).toBe(sent)
  const both = `${sent}\n\n<marks>\nMark 2 | C:\\data\\mark-2.png\n(C:\\a.png; 1-2% from the left)\n</marks>`
  expect(detachMarks(both)).toEqual({
    message: '[Picked: Poster B] but with a darker sky',
    pictures: [{ label: 'Poster B', path: pick.path }, { label: 'Mark 2', path: 'C:\\data\\mark-2.png' }],
  })
})

test('knows which pictures belong next to each other', () => {
  const item = (label: string, ratio = 0.67, kind = 'image') => ({ label, ratio, kind })
  expect(sideBySide([item('Program', 0.7, 'pdf'), item('Poster A'), item('Teaser, landscape', 1.78, 'video'), item('Poster B'), item('Logo dark', 3), item('Logo light', 3)]))
    .toEqual(['', 'pick-1', '', 'pick-1', 'pick-2', 'pick-2'])
  // Pictures that merely came together can be looked at together, but there is nothing to choose.
  expect(sideBySide([item('Home', 1.8), item('Checkout', 0.5), item('Notes', 0.7, 'pdf')])).toEqual(['side', 'side', ''])
  expect(sideBySide([item('Chart'), item('Report', 0.7, 'pdf')])).toEqual(['', ''])
})

test('knows the version before by its name', () => {
  expect(earlierNames('C:\\v2\\film-v3.mp4')).toEqual(['C:\\v2\\film-v2.mp4'])
  expect(earlierNames('C:\\a\\film v10 final.mp4')).toEqual(['C:\\a\\film v9 final.mp4', 'C:\\a\\film v09 final.mp4'])
  expect(['C:\\a\\film-v1.mp4', 'C:\\v2\\film.mp4', 'C:\\a\\mov2.mp4'].flatMap(earlierNames)).toEqual([])
})

test('speaks Turkish when Claude does', () => {
  useLanguage('turkish')
  expect([text().by('22:38'), text().image(4)]).toEqual(['en geç 22:38', 'Görüntü 4'])
  useLanguage('Japanese')
  expect(text().by('22:38')).toBe('by 22:38')
})

test('two thumbnails of one picture count as the same', () => {
  const tones = (f: (i: number) => number) => Uint8Array.from({ length: POINTS.width * POINTS.height * 3 }, (_, i) => f(i)).toBase64()
  expect(samePicture(tones(i => i % 200), tones(i => (i % 200) + 3))).toBe(true)
  expect(samePicture(tones(i => i % 200), tones(i => 200 - (i % 200)))).toBe(false)
  expect(samePicture('', '')).toBe(false)
})

// --- the finish time

const T0 = new Date(2026, 11, 30, 22, 28).getTime()
const jobAt = (at: number, minutes: number, pace = PACE) =>
  applyProgress({ ...newJob(at, null), ...pace }, { work: 'Wiring the cards.', step: 1, total: 4, minutes }, at)

test('corrects an estimate by history, model and effort', () => {
  const minutes = (pace: typeof PACE, past: Parameters<typeof forecast>[1] = []) =>
    ((forecast(jobAt(T0, 20, pace), past, T0)?.doneBy ?? 0) - T0) / MINUTE
  const high = minutes(PACE)
  // Claude tends to say too much, so 20 minutes become fewer.
  expect(high).toBeGreaterThan(5)
  expect(high).toBeLessThan(20)
  const round = (x: number) => Math.round(x * 1000) / 1000
  expect(round(minutes({ ...PACE, effort: 'max' }) / high)).toBe(1.75)
  expect(round(minutes({ ...PACE, model: 'claude-fable-5-2' }) / high)).toBe(1.6)
  expect(round(paceFactor({ model: 'claude-opus-5-5', effort: 'xhigh' }).time)).toBe(round(1.24 * 1.27))
  // Someone whose jobs take twice as long as said gets twice as long.
  const slow = Array.from({ length: 30 }, (_, i) => ({ ...PACE, at: i, estimate: 20 * MINUTE, actual: 40 * MINUTE, tokens: 9000 }))
  expect(minutes(PACE, slow)).toBeGreaterThan(35)
  expect(minutes(PACE, slow)).toBeLessThan(45)
})

test('holds still between steps, follows them, and says when a job runs long', () => {
  const start = jobAt(T0, 20)
  const early = forecast(start, [], T0)
  const due = early?.doneBy ?? 0
  expect(forecast(start, [], due - 1000)).toEqual(early)
  const after = forecast(start, [], due + 1000)
  expect(after?.late).toBe(true)
  expect((after?.doneBy ?? 0) - T0).toBeGreaterThan((due - T0) * 1.24)
  // Three of four steps in nine minutes: about three more to go.
  const fourth = applyProgress(start, { work: 'Testing', step: 4, total: 4 }, T0 + 9 * MINUTE)
  const minutes = ((forecast(fourth, [], T0 + 9 * MINUTE)?.doneBy ?? 0) - T0) / MINUTE
  expect(minutes).toBeGreaterThan(10)
  expect(minutes).toBeLessThan(25)
  expect(spinnerSuffix(fourth, [], T0 + 9 * MINUTE)).toMatch(/^▰▰▰▱ 4\/4 · by 22:\d\d · up to \d+k tokens$/)
  expect(spinnerSuffix(applyProgress(newJob(T0, null), { work: 'Looking' }, T0), [], T0)).toBe('')
})

test('asks for the time only when a job goes on without one', () => {
  const job = newJob(T0, null)
  expect(untoldNote(job, T0 + 29_000)).toBeNull()
  expect(untoldNote(job, T0 + 30_000)).toMatch(/call `mcp__showtime__progress` with your next tool call/)
  // Saying what it does is not enough, the minutes are missing.
  expect(untoldNote(applyProgress(job, { work: 'Looking' }, T0), T0 + 30_000)).not.toBeNull()
  expect(untoldNote(jobAt(T0, 10), T0 + 30_000)).toBeNull()
})

test('asks for a new estimate without hurrying, and keeps what became of the old one', () => {
  const job = { ...jobAt(1, 10), tokens: 5000 }
  expect(overdueNote(job, 9 * MINUTE)).toBeNull()
  expect(overdueNote(job, 11 * MINUTE)).toMatch(/^The 10 minutes you gave this job are up \(11 min so far\)\. Keep the scope and the quality/)
  expect(finishedJobs(job, 12 * MINUTE)).toEqual([{ ...PACE, at: 1, estimate: 10 * MINUTE, actual: 12 * MINUTE - 1, tokens: 5000, steps: [[1, 4, 0]] }])
  // The person asked for more on the way: the estimate was for another job.
  expect(finishedJobs({ ...job, interruptedAt: 5 }, 12 * MINUTE)).toEqual([])
})

// --- the mod in a session. The disk and the helper are stand-ins.

const COLORS = new Uint8Array(POINTS.width * POINTS.height * 3).fill(120).toBase64()
const answerPreview = ([command, number, path = '']: string[]): string[] => {
  if (command !== 'preview') return []
  if (path === SOUND) return [`preview\t${number}\tsound\t0\t0\t23.5\t\t1,2,3,4,5,6,7,8,1,2,3,4,5,6,7,8,1,2`]
  if (path.endsWith('.png')) return [`preview\t${number}\timage\t595\t254\t0\t${COLORS}\t`]
  if (path.endsWith('.pdf')) return [`preview\t${number}\tpdf\t560\t792\t0\t${COLORS}\t\t12`]
  return [`preview\t${number}\tvideo\t${path === WIDE ? '1920\t1080' : '1080\t1920'}\t23.5\t${COLORS}\t`]
}

/** `answer` gives the helper's lines for a command; null is a helper that ends as soon as it starts. */
const stage = (on: On, answer: ((command: string[]) => string[]) | null = () => [], platform = 'windows') => {
  const seen = {
    ran: [] as string[][], opened: [] as string[][], sent: [] as string[][], tools: [] as string[], closed: 0,
    stored: {} as Record<string, unknown>,
    /** A command that cannot be sent, once, though the helper is there. */
    refuse: '',
    /** While set, the disk does not answer. */
    busy: undefined as Promise<void> | undefined,
    /** Files that were renamed or deleted after their card was made. */
    gone: [] as string[],
    /** Raised when the files on the disk change. */
    modified: 5,
    box: '',
  }
  const disk = new Map<string, string>()
  const time = mock.clock(on, { now: 1_000_000 })
  const value = (v: unknown) => ({ value: v }) as never
  const argument = <T,>(e: unknown) => e as T
  on('session.start', (_, e) => ({ cwd: e.cwd }))
  on('session.info', () => value({ platform }))
  on('settings.read', () => value({}))
  on('store.set', (_, e) => {
    const { key, value: stored } = argument<{ key: string; value: unknown }>(e)
    seen.stored[key] = stored
    return value(undefined)
  })
  on('store.get', (_, e) => value(seen.stored[argument<{ key: string }>(e).key]))
  on('process.hookEnv', () => value({ CLAUDE_PLUGIN_DATA: 'C:\\data', CLAUDE_PID: '42', CLAUDE_CODE_SESSION_ID: 'id-1' }))
  on('env.get', (_, e) => value(argument<{ name: string }>(e).name === 'TEMP' ? 'C:\\temp' : 'yes'))
  on('fs.stat', (_, e) => (/\.mp$/.test(argument<{ path: string }>(e).path) ? { deny: 'missing' } as never
    : value({ kind: argument<{ path: string }>(e).path === FOLDER ? 'dir' : 'file', size: 38_552_740 + seen.modified, mtimeMs: seen.modified, isLink: false, version: '1' })))
  on('fs.exists', async (_, e) => {
    await seen.busy
    return value(!seen.gone.includes(argument<{ path: string }>(e).path))
  })
  on('fs.copy', () => value(undefined))
  on('fs.remove', () => value(undefined))
  on('fs.list', (_, e) => {
    const { path } = argument<{ path: string }>(e)
    const entry = (name: string, kind: string) => ({ name, kind, size: 1, mtimeMs: 5 })
    return value(path === 'C:\\temp\\claude' ? [entry('abc', 'dir')] : path.endsWith('\\images') ? [entry('16.png', 'file')] : [])
  })
  on('fs.write', (_, e) => {
    const { path, text: written } = argument<{ path: string; text: string }>(e)
    disk.set(path, written)
    return value({ isWritten: true, version: '1' })
  })
  on('fs.read', (_, e) => {
    const { path } = argument<{ path: string }>(e)
    if (path.endsWith('.cs')) return value('source')
    const known = disk.get(path)
    return known === undefined ? { deny: 'missing' } as never : value(known)
  })
  on('process.run', (_, e) => {
    seen.ran.push([...argument<{ argv: string[] }>(e).argv])
    return value({ exitCode: 0, stdout: '', stderr: '', isStdoutTruncated: false, isStderrTruncated: false })
  })
  const lines: string[] = []
  let deliver: (() => void) | undefined
  on('process.open' as never, ((_: unknown, e: { argv: string[] }) => {
    seen.opened.push([...e.argv])
    return value({ token: 'child' })
  }) as never)
  on('process.close' as never, (() => {
    seen.closed += 1
    return value(undefined)
  }) as never)
  on('process.send' as never, ((_: unknown, e: { text: string }) => {
    const command = e.text.trimEnd().split('\t')
    if (command[0] === seen.refuse) {
      seen.refuse = ''
      // The one that is let go ends a moment later.
      lines.push('EXIT')
      return { deny: 'not now' }
    }
    seen.sent.push(command)
    const own = answer?.(command) ?? []
    // A helper that ends with a request does not answer it any more.
    lines.push(...(own.includes('REST') ? [] : answerPreview(command)), ...own)
    deliver?.()
    return value(undefined)
  }) as never)
  on('process.read' as never, (async () => {
    if (answer === null) return value({ exit: { code: 0, signal: null } })
    if (lines.length === 0) await new Promise<void>(resolve => { deliver = resolve })
    const line = lines.shift() ?? ''
    if (line === 'CUT') return { deny: 'the read was cut short' }
    if (line === 'REST') return value({ exit: { code: 7, signal: null } })
    return value(line === 'EXIT' ? { exit: { code: 0, signal: null } } : { stream: 'stdout', text: `${line}\n` })
  }) as never)
  on('tool.register', (_, e) => {
    seen.tools.push(argument<{ name: string }>(e).name)
    return value({ tool: 'mcp__showtime__progress' })
  })
  on('turn.start', (_, e) => ({ turnId: e.turnId }))
  on('turn.complete', () => ({ text: '' }) as never)
  on('tool.call', () => ({ result: { stdout: 'ok' } }) as never)
  on('classic.PostToolUse', () => ({}) as never)
  on('prompt.read', () => value({ text: seen.box, cursor: seen.box.length }))
  on('prompt.fill', (_, e) => {
    seen.box += argument<{ text: string }>(e).text
    return { isFilled: true } as never
  })
  on('prompt.change', (_, e) => ({ text: e.text, cursor: e.cursor }) as never)
  on('prompt.edit', (_, e) => ({ text: e.text.slice(0, e.start) + e.inputText + e.text.slice(e.end), cursor: 0 }) as never)
  on('ui.render', ($, e) => {
    const { Text } = $.ui.resolve(e)
    const { text: shown, word = '', suffix = '' } = e.props as { text?: string; word?: string; suffix?: string }
    return <Text>{shown ?? `${word}${suffix}`}</Text>
  })
  return Object.assign(seen, { disk, time })
}

/** Starts a session and lets the helper compile. */
const begin = async ($: Engine, s?: ReturnType<typeof stage>) => {
  await $.session.start({ cwd: '/', surface: 'terminal', isInteractive: true })
  if (s === undefined) return
  await s.time.advance(120)
  await sleep(30)
}
/** Cards are asked for when a message is first on the screen, and the message draws itself again with them. */
const drawn = async ($: Engine, s: ReturnType<typeof stage>, message: object) => {
  const ui = await $.ui.mount(message as never)
  for (const wait of [60, 20]) {
    await s.time.advance(5)
    await sleep(wait)
  }
  return ui
}

/** Presses a button and lets happen what it asked for. */
const press = async (ui: Awaited<ReturnType<typeof drawn>>, s: ReturnType<typeof stage>, key: string) => {
  await ui.press({ key })
  await s.time.advance(5)
  await sleep(20)
}

test('runs nothing until a message with files is on the screen', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const prose = await drawn($, s, { ...MESSAGE, props: { text: 'I changed `a.ts`.', isFirstOfReply: true } })
  const away = await drawn($, s, { ...MESSAGE, requestId: 'message-0', props: { ...MESSAGE.props, onScreen: null } })
  expect(s.opened).toEqual([])
  await prose.unmount()
  await away.unmount()

  const ui = await drawn($, s, MESSAGE)
  expect(s.opened.length).toBe(1)
  expect(s.opened[0]?.slice(1)).toEqual(['serve', '42', 'C:\\data\\session-42', 'en'])
  expect(await ui.find({ type: 'Text', text: /C:\\/ })).toBeUndefined()
  expect((await ui.find({ type: 'Text', text: /^portrait/ }))?.text).toBe('portrait 0:23')
  expect((await ui.find({ type: 'Text', text: /XLSX/ }))?.text).toBe(' XLSX ')
  expect(s.sent.filter(c => c[0] === 'tile').length).toBe(2)
  expect(s.sent.some(c => c[0] === 'wake')).toBe(true)
  await press(ui, s, 'picture-1')
  const view = s.sent.find(c => c[0] === 'view') ?? []
  expect(view[2]).toBe('1')
  expect((s.disk.get(view[1] ?? '') ?? '').replace(/\t[^\t\n]+\.first\.jpg/g, '\tFRAME'))
    .toBe(`Teaser, portrait\t${VIDEO}\tFRAME\t\t\nTeaser, landscape\t${WIDE}\tFRAME\t\t`)
  await ui.unmount()
})

test('a press is over at once, however busy the computer is', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  let goOn = () => {}
  s.busy = new Promise<void>(resolve => { goOn = resolve })
  // The engine gives up on a press that takes ten seconds, and the card would stay shut.
  await Promise.race([press(ui, s, 'picture-1'), sleep(1000).then(() => { throw new Error('the press waited') })])
  expect(s.sent.some(c => c[0] === 'view')).toBe(false)
  goOn()
  await sleep(30)
  expect(s.sent.find(c => c[0] === 'view')?.[2]).toBe('1')
  await ui.unmount()
})

test('a changed file counts as new and is compared with the version before', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  const kept = () => s.sent.filter(c => c[0] === 'keep')
  expect(kept().map(c => c[1])).toEqual([VIDEO, WIDE])
  const copy = kept()[0]?.[2] ?? ''
  expect(copy).toMatch(/^C:\\data\\\w+\.kept\.mp4$/)
  const lineUnder = async () => (await ui.find({ type: 'Text', text: /^portrait/ }))?.text
  expect(await lineUnder()).toBe('portrait 0:23')

  s.modified = 6
  await $.turn.complete({ turnId: 't1', reason: 'answer', answer: `Fixed.\n\n${VIDEO}` } as never)
  await s.time.advance(5)
  await sleep(60)
  expect(await lineUnder()).toBe('portrait 0:23 new')
  await press(ui, s, 'picture-0')
  const list = s.disk.get(s.sent.findLast(c => c[0] === 'view')?.[1] ?? '') ?? ''
  expect(list.split('\n').map(line => line.split('\t')[3])).toEqual([copy, ''])
  await ui.unmount()
})

test('a PDF shows its pages, and a pick lands in the message box', async ($, on) => {
  const s = stage(on, ([command]) => (command === 'view' ? ['pick\tReport\tC:\\work\\report.pdf'] : []))
  await begin($, s)
  const ui = await drawn($, s, { ...MESSAGE, props: { text: 'Report | C:\\work\\report.pdf\nPoster | C:\\work\\poster.png', isFirstOfReply: true } })
  expect((await ui.find({ type: 'Text', text: /pages/ }))?.text).toBe('PDF 12 pages')
  s.box = 'I like it'
  for (const _ of [1, 2]) {
    await press(ui, s, 'picture-0')
    await sleep(40)
  }
  expect(s.box).toBe('I like it\n[Picked: Report] ')
  expect(s.disk.get(s.sent.find(c => c[0] === 'view')?.[1] ?? '')).toMatch(/^Report\tC:\\work\\report\.pdf\tC:\\data\\\w+\.png\t\t\n/)
  await ui.unmount()
})

test('without the helper, cards still open their files and folders', async ($, on) => {
  const s = stage(on, null)
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  await press(ui, s, 'file-3')
  await press(ui, s, 'folder-0')
  const exe = s.opened[0]?.[0] ?? ''
  expect(s.ran).toEqual([[exe, 'open', SHEET], [exe, 'folder', VIDEO]])
  expect(s.opened.length).toBe(1)
  await ui.unmount()
})

test('the folder still opens after the file in it got another name', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  s.gone.push(VIDEO)
  await press(ui, s, 'folder-0')
  expect(s.ran.map(argv => argv.slice(1))).toEqual([['open', FOLDER]])
  s.gone.push(FOLDER)
  await press(ui, s, 'folder-0')
  expect(s.ran.length).toBe(1)
  await ui.unmount()
})

test('a folder that Claude hands over opens itself, not the one around it', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const ui = await drawn($, s, { ...MESSAGE, props: { ...MESSAGE.props, text: `Everything | ${FOLDER}` } })
  await press(ui, s, 'folder-0')
  expect(s.ran.map(argv => argv.slice(1))).toEqual([['open', FOLDER]])
  await ui.unmount()
})

test('a helper that ends comes back and learns the tiles again', async ($, on) => {
  let end = false
  const s = stage(on, ([command]) => (command === 'wake' && end ? ['EXIT'] : []))
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  end = true
  await s.time.advance(100)
  await ui.unmount()
  const again = await drawn($, s, MESSAGE)
  end = false
  s.sent.length = 0
  await s.time.advance(3000)
  await sleep(60)
  expect(s.opened.length).toBe(2)
  expect(s.sent.filter(c => c[0] === 'tile').length).toBe(2)
  await again.unmount()
})

test('a helper that rests just as a file is asked for does not cost the file its picture', async ($, on) => {
  let rest = true
  const s = stage(on, ([command]) => {
    if (command !== 'preview' || !rest) return []
    rest = false
    return ['REST']
  })
  await begin($, s)
  const ui = await drawn($, s, { ...MESSAGE, props: { text: `Teaser | ${VIDEO}`, isFirstOfReply: true } })
  expect((await ui.find({ type: 'Text', text: /^portrait/ }))?.text).toBe('portrait 0:23')
  expect(s.opened.length).toBe(2)
  await ui.unmount()
})

test('a request that could not be sent goes to the next helper, whatever becomes of the last', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  s.refuse = 'preview'
  const ui = await drawn($, s, { ...MESSAGE, props: { text: `Teaser | ${VIDEO}`, isFirstOfReply: true } })
  await s.time.advance(400)
  await sleep(60)
  expect((await ui.find({ type: 'Text', text: /^portrait/ }))?.text).toBe('portrait 0:23')
  await ui.unmount()
})

test('the helper stays when the message that started it leaves the screen', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const first = await drawn($, s, { ...MESSAGE, props: { text: `Teaser | ${VIDEO}`, isFirstOfReply: true } })
  expect(s.opened.length).toBe(1)
  await first.unmount()
  await s.time.advance(5000)
  await sleep(60)
  const second = await drawn($, s, { ...MESSAGE, requestId: 'message-2', props: { text: `Teaser | ${WIDE}`, isFirstOfReply: true } })
  expect((await second.find({ type: 'Text', text: /^landscape/ }))?.text).toBe('landscape 0:23')
  expect([s.opened.length, s.closed]).toEqual([1, 0])
  await second.unmount()
})

test('a long wait that is cut short does not start a second helper', async ($, on) => {
  let cut = true
  const s = stage(on, ([command]) => (command === 'wake' && cut ? ['CUT', 'CUT'] : []))
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  await s.time.advance(70)
  await sleep(40)
  cut = false
  await press(ui, s, 'play-0')
  await s.time.advance(70_000)
  await sleep(40)
  expect([s.opened.length, s.closed]).toEqual([1, 0])
  expect(s.sent.some(c => c[0] === 'play')).toBe(true)
  await ui.unmount()
})

test('a card made while the helper still compiles gets its picture afterwards', async ($, on) => {
  const s = stage(on)
  await begin($)
  const ui = await $.ui.mount({ ...MESSAGE } as never)
  await s.time.advance(5)
  await sleep(40)
  expect(await ui.find({ key: 'picture-0' })).toBeUndefined()
  await s.time.advance(120)
  await sleep(80)
  expect(await ui.find({ key: 'picture-0' })).toBeDefined()
  expect(s.opened.length).toBe(1)
  await ui.unmount()
})

test('a sound plays in its card: pause, jump, speed', async ($, on) => {
  let playing = 0
  const s = stage(on, ([command, path, place]) => {
    if (command === 'play') return [`sound\t${path}\t11.75\t23.5\t${(playing = 1 - playing)}\t1`]
    if (command === 'seek') return [`sound\t${path}\t${Number(place) * 23.5}\t23.5\t1\t1`]
    if (command === 'speed') return [`sound\t${SOUND}\t11.75\t23.5\t1\t1.25`]
    return []
  })
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  const about = () => s.sent.filter(c => ['load', 'play', 'seek', 'speed'].includes(c[0] ?? ''))
  expect(about()).toEqual([['load', SOUND]])
  await press(ui, s, 'play-0')
  expect((await ui.find({ key: 'play-0' }))?.text).toMatch(/^▌▌/)
  await press(ui, s, 'seek-0-3')
  expect((await ui.find({ type: 'Text', text: / \/ / }))?.text).toBe('0:07 / 0:23')
  await press(ui, s, 'speed-0')
  expect((await ui.find({ key: 'speed-0' }))?.text).toBe('1.25x')
  expect(about().slice(1)).toEqual([['play', SOUND], ['seek', SOUND, '0.3333'], ['speed']])
  await ui.unmount()
})

test('what the person sends gets cards too', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const message = (shown: string, requestId: string) => ({
    ...MESSAGE, component: 'UserMessage', requestId, props: { text: shown, origin: { kind: 'composer' }, isExpanded: false },
  })
  const picture = await drawn($, s, message('[Image #16] look', 'user-1'))
  expect((await picture.find({ type: 'Text', text: /^Image 16$/ }))?.text).toBe('Image 16')
  const video = await drawn($, s, message(`${VIDEO} what do you think`, 'user-2'))
  expect(await video.find({ key: 'picture-0' })).toBeDefined()
  expect((await video.find({ type: 'Text', text: /do you think/ }))?.text).toBe('teaser-portrait.mp4 what do you think')
  await picture.unmount()
  await video.unmount()
})

test('shows what sits in the message box before it is sent', async ($, on) => {
  const s = stage(on, ([command, number]) => (command === 'clipboard'
    ? [`clipboard\t${number}\tC:\\data\\pasted-${number}.source.png\tC:\\data\\pasted-${number}\timage\t595\t254\t0\t${COLORS}\t`] : []))
  await begin($, s)
  const band = await $.ui.mount({
    plugin: 'showtime', component: 'AbovePrompt', requestId: 'band', surface: 'terminal',
    props: { hasSurvey: false, isCollapsed: false, isWorking: false, maxRows: 20 },
  } as never)
  const box = $.prompt as unknown as Record<'edit' | 'change', (e: object) => Promise<unknown>>
  const settle = async () => {
    await s.time.advance(5)
    await sleep(60)
  }
  const type = async (before: string, inputText: string, start = before.length) => {
    await box.edit({ origin: { kind: 'composer' }, text: before, cursor: before.length, start, end: before.length, inputText })
    await settle()
  }
  await type('', 'h')
  expect(s.sent).toEqual([])
  await box.change({ text: '[Image #19] ', cursor: 3, origin: { kind: 'engine' } })
  await settle()
  expect(s.sent.filter(c => c[0] === 'clipboard')).toEqual([['clipboard', '19']])
  expect((await band.find({ type: 'Text', text: /^Image/ }))?.text).toBe('Image 19')

  await type('[Image #19] ', `"${VIDEO}"`)
  const video = async () => (await band.find({ type: 'Text', text: /portrait/ }))?.text
  expect(await video()).toBe('teaser-portrait.mp4')
  // Deleting the end of the extension takes the card away, typing it again brings it back.
  await type(VIDEO, '', VIDEO.length - 1)
  expect(await video()).toBeUndefined()
  await type(VIDEO.slice(0, -1), '4')
  expect(await video()).toBe('teaser-portrait.mp4')

  await type('', SOUND)
  await press(band, s, 'play-0')
  expect(s.sent.filter(c => c[0] === 'play')).toEqual([['play', SOUND]])
  await box.change({ text: '', cursor: 0, origin: { kind: 'clear' } })
  await settle()
  expect(await band.find({ key: 'play-0' })).toBeUndefined()
  await band.unmount()
})

const SPINNER = {
  plugin: 'showtime', component: 'Spinner', requestId: 'spinner', surface: 'terminal', props: { word: 'Crunching', suffix: '', message: null },
} as never
const report = ($: Engine, input: object) => $.tool.call({ tool: 'mcp__showtime__progress', ...input } as never)

test('Claude reports its progress and the spinner line shows it; `claude -p` is left alone', async ($, on) => {
  const s = stage(on)
  await $.session.start({ cwd: '/', surface: null, isInteractive: false })
  expect([s.tools, s.opened]).toEqual([[], []])

  await begin($, s)
  expect(s.tools).toEqual(['progress'])
  await $.turn.start({ text: 'a long job', turnId: 't1' })
  const ui = await $.ui.mount(SPINNER)
  const line = async () => (await ui.find({ type: 'Text' }))?.text ?? ''
  expect(await line()).toBe('Crunching')
  expect(await report($, { work: 'Cutting the film', step: 2, total: 4, minutes: 12 })).toMatchObject({ result: 'ok' })
  expect(await line()).toMatch(/^Cutting the film · ▰▱▱▱ 2\/4 · by \d\d:\d\d · up to \d+k tokens $/)

  // When the minutes are up, the next tool answer carries one note and the line redraws itself.
  const notes = async () => (await $.tool.call({ tool: 'Bash', command: 'ls' }) as { context?: string[] }).context?.length ?? 0
  expect(await notes()).toBe(0)
  await s.time.advance(13 * MINUTE)
  expect(await line()).toMatch(/running long, by/)
  expect([await notes(), await notes()]).toEqual([1, 0])

  // A message during the job and a task that reports back keep the line; a new job starts clean.
  await $.turn.start({ text: 'one more thing', turnId: 't2' })
  expect(await line()).toMatch(/^Cutting the film/)
  await $.turn.complete({ turnId: 't2', reason: 'answer', answer: 'Done.' } as never)
  await $.turn.start({ text: '<task-notification>\n<task-id>b1</task-id>', turnId: 't3' })
  expect(await line()).toMatch(/^Cutting the film/)
  await $.turn.complete({ turnId: 't3', reason: 'answer', answer: 'Done.' } as never)
  await $.turn.start({ text: 'something else', turnId: 't4' })
  expect(await line()).toBe('Crunching')
  await ui.unmount()
})

test('a job that goes on without a time is asked for one, once', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  const notes = async () => (await $.tool.call({ tool: 'Bash', command: 'ls' }) as { context?: string[] }).context ?? []
  await $.turn.start({ text: 'a long job', turnId: 't1' })
  expect(await notes()).toEqual([])
  await s.time.advance(31_000)
  // Tools often run side by side; one of them carries the note.
  const [first, second] = await Promise.all([notes(), notes()])
  expect([...first, ...second]).toHaveLength(1)
  expect(await notes()).toEqual([])

  // The next job gets its own, unless Claude has said it already.
  await $.turn.complete({ turnId: 't1', reason: 'answer', answer: 'Done.' } as never)
  await $.turn.start({ text: 'another one', turnId: 't2' })
  await s.time.advance(31_000)
  expect(await notes()).toHaveLength(1)
  await $.turn.complete({ turnId: 't2', reason: 'answer', answer: 'Done.' } as never)
  await $.turn.start({ text: 'and one more', turnId: 't3' })
  await report($, { work: 'Cutting the film', step: 1, total: 4, minutes: 12 })
  await s.time.advance(31_000)
  expect(await notes()).toEqual([])
})

test('learns how long a finished job took', async ($, on) => {
  const s = stage(on)
  await begin($, s)
  await $.turn.start({ text: 'job', turnId: 't1' })
  await report($, { work: 'Reading', step: 1, total: 2, minutes: 10 })
  const classic = ($ as unknown as { classic: { PostToolUse: (e: object) => Promise<unknown> } }).classic
  await classic.PostToolUse({
    hook_event_name: 'PostToolUse', tool_name: 'Bash', tool_input: {}, tool_response: {}, tool_use_id: 'x', session_id: 's',
    transcript_path: '', cwd: '/', model: 'claude-opus-5-6', effort: { level: 'max' },
  })
  await s.time.advance(4 * MINUTE)
  await report($, { work: 'Writing', step: 2, total: 2 })
  await s.time.advance(2 * MINUTE)
  const usage = { model: 'claude-opus-5-6', input_tokens: 1, output_tokens: 4200, cache_creation_input_tokens: 0, cache_read_input_tokens: 0 }
  await $.turn.complete({ turnId: 't1', reason: 'answer', answer: 'Done.', usage } as never)
  expect(s.stored['finished']).toMatchObject([{
    model: 'claude-opus-5-6', effort: 'max', estimate: 10 * MINUTE, actual: 6 * MINUTE, tokens: 4200, steps: [[1, 2, 0], [2, 2, 4 * MINUTE]],
  }])
})

test('elsewhere than Windows only the finish time runs', async ($, on) => {
  const s = stage(on, () => [], 'macos')
  await begin($, s)
  const ui = await drawn($, s, MESSAGE)
  expect([s.tools, s.opened, s.ran]).toEqual([['progress'], [], []])
  expect(await ui.find({ type: 'Button' })).toBeUndefined()
  await ui.unmount()
})

test('reads the helper\'s previews', () => {
  expect(readPreview('sound\t0\t0\t20.349\t\t7,4,1'.split('\t'))).toEqual({ kind: 'sound', width: 0, height: 0, seconds: 20.349, colors: '', wave: [7, 4, 1], pages: 0 })
  expect(readPreview(['none']).kind).toBe('none')
})
