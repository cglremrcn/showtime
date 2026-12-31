import { atom, read, update } from 'claude-code'
import type { EngineInterface, Register } from 'claude-code'

import type { FinishedJob, Job, Mark, Pick } from '../types'
import { buildHelper } from './build'
import {
  cleanUp, makeCards, makeOwnCards, openSoundsAhead, pastedNumbers, retryCards, setKeepsVersions, showPasted, teachHelper,
  whereAmI,
} from './cards'
import { drawPictures, drawSmall, openFile } from './draw'
import type { LabeledCard } from './draw'
import { applyProgress, finishedJobs, forecast, newJob, overdueNote, PROGRESS_TOOL, spinnerSuffix, untoldNote } from './estimate'
import { configureHelper, send } from './helper'
import { attachMarks, attachPicks, detachMarks } from './marks'
import { baseName, findPaths, hasPath, hidePaths, parentFolder, withoutExtension } from './paths'
import { languageCode, text, useLanguage } from './text'
import { TILE } from './tile'

const cards = atom({ plugin: 'showtime', key: 'cards' } as const, {}, { shape: 'card-3' })
const helper = atom({ plugin: 'showtime', key: 'helper' } as const, '')
const marks = atom({ plugin: 'showtime', key: 'marks' } as const, [] as Mark[])
const picks = atom({ plugin: 'showtime', key: 'picks' } as const, [] as Pick[])
const pasted = atom({ plugin: 'showtime', key: 'pasted' } as const, {} as Record<string, string>)
const draft = atom({ plugin: 'showtime', key: 'draft' } as const, [] as string[])
const job = atom({ plugin: 'showtime', key: 'job' } as const, null, { shape: 'job-1' })
const finished = atom({ plugin: 'showtime', key: 'finished' } as const, [] as FinishedJob[])

const TOOL = 'mcp__showtime__progress'
const MOST_IN_A_MESSAGE = 24

const FILES_NOTE = 'The user\'s terminal draws file cards (the showtime mod). When you hand over files, list them in a code block, '
  + 'one per line, as `Short name | C:\\full\\path`: the mod hides the path and draws a clickable preview card in its place. '
  + 'A `<marks>` block in a user message lists spots they framed in a video, picture or PDF; open the picture it names to see '
  + 'each one. A `<picks>` block lists the files they chose from the ones you offered.'

// A turn nobody typed: a background task or another agent reports back. The job goes on.
const AUTOMATIC = /^\s*(?:$|<task-notification>|\[SYSTEM NOTIFICATION|<cross-session-message|Another Claude session)/
const reportedTasks = (message: string) => [...message.matchAll(/<task-id>([^<]+)<\/task-id>/g)].map(m => m[1] ?? '')
const startedTask = (result: unknown): string => {
  if (typeof result !== 'object' || result === null) return ''
  const { backgroundTaskId, status, agentId } = result as Record<string, unknown>
  if (typeof backgroundTaskId === 'string') return backgroundTaskId
  return status === 'async_launched' && typeof agentId === 'string' ? agentId : ''
}

// Only a terminal with a person in front of it; `claude -p` runs are left alone.
let active = false
// Files need Windows. The finish time works everywhere.
let windows = false
let progress = true
/** Whether the message box holds anything with a card. If not, typing is not looked at beyond one test. */
let draftHasCards = false

/** Work that goes on after the hook that asks for it. */
type Errand =
  | { kind: 'cards'; messages: string[] }
  | { kind: 'own cards'; message: string }
  | { kind: 'draft'; message: string; justPasted: boolean }
  | { kind: 'sounds'; cards: LabeledCard[] }
  | { kind: 'wake' | 'redraw' }

async function run($: EngineInterface, errand: Errand): Promise<unknown> {
  switch (errand.kind) {
    case 'cards': return makeCards($, errand.messages)
    case 'own cards': return makeOwnCards($, errand.message)
    case 'draft': return followDraft($, errand.message, errand.justPasted)
    case 'sounds': return openSoundsAhead($, errand.cards)
    case 'wake': return send('wake')
    case 'redraw': return redrawWhenDue($)
  }
}
/** Bound to the session's own `$` when it starts. A message's stops working when the message leaves the screen. */
let later: (errand: Errand) => void = () => undefined

const requested = new Set<string>()
/** Asks for a message's missing cards once. The drawing does not wait for them. */
const requestOnce = (key: string, errand: Errand) => {
  if (requested.has(key)) return
  if (requested.size > 500) requested.clear()
  requested.add(key)
  later(errand)
}

let wokenAt = -1000
/** Called when cards enter the screen or move. Between such calls the painter sleeps. */
const onScreen = async ($: EngineInterface, visible: LabeledCard[]) => {
  if (visible.some(card => card.kind === 'sound')) later({ kind: 'sounds', cards: visible })
  if (!visible.some(card => card.tile > 0)) return
  const now = await $.clock.now()
  if (now - wokenAt < 60) return
  wokenAt = now
  later({ kind: 'wake' })
}

/** Follows the pictures and paths in the message box, so that their previews show before the message is sent. */
const followDraft = async ($: EngineInterface, message: string, justPasted: boolean) => {
  const numbers = pastedNumbers(message)
  const items = [...numbers.map(n => `#${n}`), ...findPaths(message, true).map(p => p.readings[0] ?? '')]
  const before = await read($, draft)
  if (items.join('|') === before.join('|')) return
  draftHasCards = items.length > 0
  const added = numbers.filter(n => !before.includes(`#${n}`))
  // One new picture was pasted or dragged just now. Several at once come back from the prompt history.
  const number = justPasted && added.length === 1 ? added[0] : undefined
  if (number !== undefined) await update($, pasted, ({ [number]: _, ...rest }) => rest)
  await update($, draft, () => items)
  if (number !== undefined) await send('clipboard', number)
  if (items.length > numbers.length) await makeCards($, [message], true)
}

let latestTimer = 0
/** Redraws the spinner line when the time on it has passed. Nothing runs in between. */
const redrawWhenDue = async ($: EngineInterface) => {
  const timer = ++latestTimer
  const current = await read($, job)
  const now = await $.clock.now()
  const expected = current === null || current.done ? null : forecast(current, await read($, finished), now)
  if (expected === null) return
  $.clock.after(Math.max(1000, expected.doneBy - now + 1000), async () => {
    if (timer !== latestTimer) return
    await update($, job, j => (j === null ? j : { ...j }))
    await redrawWhenDue($)
  })
}

export const register: Register = (on, options) => {
  progress = options?.['progress'] !== false
  setKeepsVersions(options?.['versions'] !== false)
  let remindedFor = -1

  // --- the finish time. Claude reports through a tool, the spinner line shows it, and every finished job
  // makes the next forecast better.

  on('turn.start', async ($, e, next) => {
    if (active && progress && e.agentId === undefined) {
      const now = await $.clock.now()
      const reported = reportedTasks(e.text), automatic = AUTOMATIC.test(e.text)
      // A message written before the job is done belongs to it: the line stays, and earlier estimates no longer count.
      await update($, job, j => (j === null || (j.done && !automatic) ? newJob(now, j) : {
        ...j, done: false, background: j.background.filter(id => !reported.includes(id)), interruptedAt: automatic ? j.interruptedAt : now,
      }))
    }
    return next(e)
  })

  on('tool.offer', { tool: TOOL }, ($, e, next) => (e.agentId === undefined ? next(e) : { isOffered: false }))
    .catch(($, e, next) => next(e))

  on('tool.call', async ($, e, next) => {
    if (!active || !progress || e.agentId !== undefined) return next(e)
    if ((e.tool as string) === TOOL) {
      const input = e as unknown as Record<string, unknown>
      const now = await $.clock.now()
      await update($, job, j => applyProgress(j ?? newJob(now, null), input, now))
      later({ kind: 'redraw' })
      return { result: 'ok' }
    }
    const answer = await next(e)
    if (answer.deny !== undefined) return answer
    const task = startedTask(answer.result)
    if (task !== '') await update($, job, j => (j === null ? j : { ...j, background: [...j.background, task] }))
    const now = await $.clock.now(), current = await read($, job)
    if (current === null) return answer
    const note = untoldNote(current, now) ?? overdueNote(current, now), about = current.estimates.at(-1)?.at ?? current.startedAt
    if (note === null || about === remindedFor) return answer
    remindedFor = about
    return { ...answer, context: [...(answer.context ?? []), note] }
  }).catch(($, e, next) => next(e))

  on('classic.PostToolUse', async ($, e, next) => {
    if (active && progress && e.agent_id === undefined) {
      const model = e.model ?? '', effort = e.effort?.level ?? ''
      const current = await read($, job)
      if (current !== null && model !== '' && (current.model !== model || current.effort !== effort)) {
        await update($, job, j => (j === null ? j : { ...j, model, effort }))
      }
    }
    return next(e)
  }).catch(($, e, next) => next(e))

  // Reports that arrive during a turn are appended as rows and start no turn of their own.
  on('session.append', { door: ['delivery', 'attachment'] }, async ($, e, next) => {
    const content = e.message.content
    if (active && progress && e.agentId === undefined) {
      const parts = typeof content === 'string' ? [content] : content.flatMap(b => ('text' in b && typeof b.text === 'string' ? [b.text] : []))
      const reported = parts.filter(part => part.includes('<task-id>')).flatMap(reportedTasks)
      if (reported.length > 0) {
        await update($, job, j => (j === null ? j : { ...j, background: j.background.filter(id => !reported.includes(id)) }))
      }
    }
    return next(e)
  }).catch(($, e, next) => next(e))

  on('ui.render', { component: 'Spinner' }, async ($, e, next) => {
    const current: Job | null = await read($, job)
    if (current === null || (current.estimates.length === 0 && current.work === '')) return next(e)
    const suffix = spinnerSuffix(current, await read($, finished), await $.clock.now())
    return next({ ...e, props: { ...e.props, word: current.work || e.props.word, suffix: suffix === '' ? ' ' : ` · ${suffix} ` } })
  })

  // What the tool says is on the spinner line, so its row stays hidden.
  on('ui.render', { component: 'ToolUse' }, ($, e, next) => {
    if (e.props.tool !== TOOL || e.props.isExpanded === true || e.props.isErrored) return next(e)
    const { Box } = $.ui.resolve(e)
    return <Box />
  })

  on('turn.complete', async ($, e, next) => {
    const answer = await next(e)
    if (!active || e.agentId !== undefined) return answer
    if (progress) {
      const now = await $.clock.now(), tokens = e.usage?.output_tokens ?? 0
      await update($, job, j => (j === null ? j : { ...j, tokens: j.tokens + tokens, done: e.reason === 'answer' && j.background.length === 0 }))
      const current = await read($, job)
      const learned = current?.done === true ? finishedJobs(current, now) : []
      if (learned.length > 0) {
        // Other sessions write here too. A job that goes on by itself replaces its own earlier entry.
        const stored = await $.store.get('finished').catch(() => undefined)
        const others = ((Array.isArray(stored) ? stored : []) as FinishedJob[]).filter(s => !learned.some(l => l.at === s.at))
        const all = [...others, ...learned].slice(-200)
        await $.store.set('finished', all)
        await update($, finished, () => all)
      }
    }
    // Files that were missing or have changed get another look.
    requested.clear()
    if (windows && findPaths(e.answer).length > 0) later({ kind: 'cards', messages: [e.answer] })
    return answer
  })

  // --- the session

  on('session.start', async ($, e, next) => {
    const started = await next(e)
    active = e.isInteractive && e.surface === 'terminal'
    later = errand => {
      $.clock.after(1, () => run($, errand).catch(error => $.ui.log(`showtime: no ${errand.kind}: ${String(error)}`, { to: 'debug' })))
    }
    if (!active) return started
    windows = (await $.session.info()).platform === 'windows'
    useLanguage(await $.settings.read({ key: 'language' }).catch(() => undefined))
    if (progress) {
      const stored = await $.store.get('finished').catch(() => undefined)
      if (Array.isArray(stored)) await update($, finished, () => stored as FinishedJob[])
      await $.tool.register({
        name: 'progress', description: PROGRESS_TOOL.description, inputSchema: PROGRESS_TOOL.inputSchema,
        isDeferred: false, isReadOnly: true, isConcurrencySafe: true,
      }).catch(error => $.ui.log(`showtime: no progress tool: ${String(error)}`, { to: 'debug' }))
      void redrawWhenDue($)
    }
    if (!windows) return started

    const prepare = async () => {
      const exe = await buildHelper($, (await whereAmI($)).data)
      await update($, helper, () => exe)
      return exe
    }
    const anyPicture = async () => Object.values(await read($, cards)).some(card => card.tile > 0)
    configureHelper($, {
      command: async () => {
        const { session, pid } = await whereAmI($), exe = await read($, helper)
        return exe === '' ? undefined : [exe, 'serve', pid, session, languageCode()]
      },
      started: () => teachHelper($),
      needed: anyPicture,
      soundFailed: path => openFile($, path),
      pasted: (number, path, cache, preview) => showPasted($, number, path, cache, preview),
    })
    draftHasCards = (await read($, draft)).length > 0
    // The state outlives a reload. After an update it still names the old helper, which must not start again.
    await update($, helper, () => '')
    // Compiling takes a second or two, once per version, and much longer on a busy machine. Cards made
    // before it is done get their pictures afterwards.
    $.clock.after(100, async () => {
      const exe = await prepare()
      if (exe === '') return
      await retryCards($)
      // Cards already on the screen are handed to the new helper.
      if (await anyPicture()) await send('wake')
      await cleanUp($, exe).catch(() => undefined)
    })
    return started
  })

  on('prompt.compose', async ($, e, next) => {
    const prompt = await next(e)
    if (!active || !windows) return prompt
    return { sections: [...prompt.sections, { id: 'showtime:files', text: FILES_NOTE, scope: 'session' as const }] }
  }).catch(($, e, next) => next(e))

  // --- the message box

  on('prompt.edit', async ($, e, next) => {
    const box = await next(e)
    if (active && windows && (draftHasCards || hasPath(box.text))) {
      later({ kind: 'draft', message: box.text, justPasted: e.inputText.includes('[Image #') })
    }
    return box
  }).catch(($, e, next) => next(e))

  on('prompt.change', async ($, e, next) => {
    const box = await next(e)
    if (active && windows && (draftHasCards || e.text.includes('[Image #') || hasPath(e.text))) {
      later({ kind: 'draft', message: e.text, justPasted: e.origin.kind === 'engine' })
    }
    return box
  })

  on('prompt.submit', async ($, e, next) => {
    if (!active) return next(e)
    if (progress && e.turnId !== undefined && e.isMeta !== true) {
      const now = await $.clock.now()
      await update($, job, j => (j === null ? j : { ...j, interruptedAt: now }))
    }
    const message = attachPicks(attachMarks(e.text, await read($, marks)), await read($, picks))
    return next(message === e.text ? e : { ...e, text: message })
  }).catch(($, e, next) => next(e))

  on('ui.render', { component: 'AbovePrompt' }, async ($, e, next) => {
    const items = await read($, draft)
    if (items.length === 0 || e.surface !== 'terminal' || e.props.hasSurvey) return next(e)
    const files = await read($, pasted), known = await read($, cards)
    const visible = items.flatMap((item): LabeledCard[] => {
      const number = item.startsWith('#') ? item.slice(1) : undefined
      const card = known[number === undefined ? item : files[number] ?? '']
      return card === undefined || card.kind === 'folder' ? [] : [{ ...card, label: number === undefined ? card.name : text().image(number) }]
    })
    if (visible.length === 0 || e.props.maxRows <= TILE.rows + 1) return next(e)
    await onScreen($, visible)
    const pictures = visible.filter(card => card.ratio > 0), small = visible.filter(card => card.ratio === 0)
    const { Box } = $.ui.resolve(e)
    return (
      <Box flexDirection="column" marginLeft={1}>
        {pictures.length > 0 && await drawPictures($, e, pictures, 'draft', false)}
        {small.length > 0 && await drawSmall($, e, small)}
      </Box>
    )
  })

  // --- messages

  on('ui.render', { component: 'UserMessage' }, async ($, e, next) => {
    const { message, pictures: marked } = detachMarks(e.props.text)
    const numbers = pastedNumbers(message), paths = findPaths(message, true)
    const expected = numbers.length + marked.length + paths.length
    if (!windows || e.surface !== 'terminal' || expected === 0) return next(e)
    const files = numbers.length > 0 ? await read($, pasted) : {}, known = await read($, cards)
    const visible = [
      ...numbers.map(n => ({ label: text().image(n), card: known[files[n] ?? ''] })),
      ...marked.map(m => ({ label: m.label, card: known[m.path] })),
      ...paths.map(p => {
        const card = p.readings.map(path => known[path]).find(c => c !== undefined)
        return { label: p.label || card?.name || '', card }
      }),
    ].flatMap(({ label, card }): LabeledCard[] => (card === undefined ? [] : [{ ...card, label }]))
    if (e.props.onScreen !== null) {
      const original = e.props.text
      if (numbers.length > 0 || visible.length < expected) requestOnce(original, { kind: 'own cards', message: original })
      await onScreen($, visible)
    }
    const shown = paths.length > 0 ? hidePaths(message, options => options.some(path => known[path] !== undefined), true) || baseName(message) : message
    const drawn = await next(shown === e.props.text ? e : { ...e, props: { ...e.props, text: shown } })
    const pictures = visible.filter(card => card.ratio > 0), small = visible.filter(card => card.ratio === 0 && card.kind !== 'folder')
    if (pictures.length + small.length === 0) return drawn
    const { Box } = $.ui.resolve(e)
    return (
      <Box flexDirection="column">
        {drawn}
        <Box flexDirection="column" rowGap={1} marginTop={1} marginLeft={1}>
          {pictures.length > 0 && await drawPictures($, e, pictures, `user-${e.requestId}`, false)}
          {small.length > 0 && await drawSmall($, e, small)}
        </Box>
      </Box>
    )
  })

  on('ui.render', { component: 'AssistantMessage' }, async ($, e, next) => {
    const paths = findPaths(e.props.text)
    if (paths.length === 0 || !windows) return next(e)
    const known = await read($, cards)
    const found = paths.flatMap(({ readings, label }): LabeledCard[] => {
      const card = readings.map(path => known[path]).find(c => c !== undefined)
      return card === undefined ? [] : [{ ...card, label: label || withoutExtension(card.name) }]
    })
    if (e.props.onScreen !== null) {
      const message = e.props.text
      if (found.length < paths.length) requestOnce(paths.map(p => p.readings[0]).join('|'), { kind: 'cards', messages: [message] })
      await onScreen($, found)
    }
    if (found.length === 0) return next(e)

    const { Box, Button, Text } = $.ui.resolve(e)
    const shown = hidePaths(e.props.text, options => options.some(path => known[path] !== undefined))
    const drawn = shown === '' ? null : await next({ ...e, props: { ...e.props, text: shown } })
    const visible = found.slice(0, MOST_IN_A_MESSAGE)
    const pictures = visible.filter(card => card.ratio > 0), small = visible.filter(card => card.ratio === 0 && card.kind !== 'folder')
    // One button per folder; it opens with the first of its files selected.
    const folders = new Map<string, string>()
    for (const card of visible) {
      const folder = card.kind === 'folder' ? card.path : parentFolder(card.path)
      if (!folders.has(folder.toLowerCase())) folders.set(folder.toLowerCase(), card.path)
    }
    return (
      <Box flexDirection="column">
        {drawn}
        <Box flexDirection="column" rowGap={1} marginTop={drawn === null ? 0 : 1} marginLeft={1}>
          {pictures.length > 0 && await drawPictures($, e, pictures, e.requestId)}
          {small.length > 0 && await drawSmall($, e, small)}
          <Box flexDirection="row" flexWrap="wrap" columnGap={3} marginLeft={1}>
            {[...folders].slice(0, 4).map(([folder, path], i) => (
              <Box flexDirection="row" gap={1}>
                <Button key={`folder-${i}`} label={text().openFolder} onPress={() => openFile($, path, true)} />
                <Text dimColor>{baseName(path.toLowerCase() === folder ? path : parentFolder(path))}</Text>
              </Box>
            ))}
          </Box>
          {found.length > MOST_IN_A_MESSAGE && <Text dimColor>{text().more(found.length - MOST_IN_A_MESSAGE)}</Text>}
        </Box>
      </Box>
    )
  })
}
