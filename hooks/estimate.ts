import type { FinishedJob, Job, Pace } from '../types'
import { SEED } from './seed'
import { decimal, text } from './text'

const MINUTE = 60_000

/** How many jobs should finish before the time shown: a little over 80%, to hold with little history too. */
const COVERAGE = 0.82

// How model and effort change a job of the same number of steps, measured over 2,000 jobs: [time, tokens],
// where Opus 5.6 on high effort is 1.
const MODELS: readonly (readonly [RegExp, number, number])[] = [
  [/haiku/, 0.47, 0.6], [/sonnet/, 0.85, 0.82], [/fable|mythos/, 1.6, 1.24], [/opus-(?:4|5-[0-5])/, 1.24, 0.92],
]
const EFFORTS: Record<string, readonly [number, number]> = {
  low: [0.66, 0.69], medium: [0.85, 0.81], high: [1, 1], xhigh: [1.27, 1.19], max: [1.75, 2.06],
}
export const paceFactor = ({ model, effort }: Pace) => {
  const [, modelTime = 1, modelTokens = 1] = MODELS.find(([name]) => name.test(model)) ?? []
  const [effortTime, effortTokens] = EFFORTS[effort] ?? [1, 1]
  return { time: modelTime * effortTime, tokens: modelTokens * effortTokens }
}

export const newJob = (now: number, previous: Job | null): Job => ({
  startedAt: now, estimates: [], step: 0, total: 0, stepAt: now, steps: [], work: '', tokens: 0, background: [],
  done: false, interruptedAt: 0, model: previous?.model ?? '', effort: previous?.effort ?? '',
})

const positive = (value: unknown): number | undefined => {
  const number = typeof value === 'string' ? Number(value) : value
  return typeof number === 'number' && Number.isFinite(number) && number > 0 ? number : undefined
}

/** Takes in what Claude said through the `progress` tool. */
export const applyProgress = (job: Job, input: Record<string, unknown>, now: number): Job => {
  const minutes = positive(input['minutes']), step = positive(input['step']), total = positive(input['total'])
  const work = typeof input['work'] === 'string'
    ? input['work'].replace(/[*_`\s]+/g, ' ').replace(/[.…:\s]+$/, '').trim().slice(0, 60) : ''
  const moved = step !== undefined && total !== undefined && (step !== job.step || total !== job.total)
  return {
    ...job,
    work: work === '' ? job.work : work,
    ...(moved && {
      step: Math.min(step, total), total, stepAt: now,
      steps: [...job.steps, [step, total, now] satisfies Job['steps'][number]].slice(-40),
    }),
    ...(minutes !== undefined && {
      estimates: [...job.estimates, { at: now, length: minutes * MINUTE, tokens: job.tokens }],
    }),
  }
}

type Sample = { value: number; weight: number }

const quantile = (samples: readonly Sample[], share: number): number => {
  const sorted = [...samples].sort((a, b) => a.value - b.value)
  const all = sorted.reduce((sum, s) => sum + s.weight, 0)
  let passed = 0
  for (const s of sorted) if ((passed += s.weight) >= all * share) return s.value
  return 0
}
const similarity = (a: number, b: number) => Math.exp(-0.5 * (Math.log(a / b) / 0.8) ** 2) + 0.05

/**
 * Every past job answers for this one: "when you said that, it took this long". Estimates of a similar
 * length weigh more, and so do this person's own jobs, the same model and effort, and recent ones.
 */
const samplesFor = (past: readonly FinishedJob[], estimate: number, pace: Pace, what: 'time' | 'tokens'): Sample[] => {
  const factor = paceFactor(pace)[what], minutes = estimate / MINUTE
  return [
    ...SEED.map(([said, time, tokens]) => ({
      value: (what === 'time' ? estimate * time : minutes * tokens) * factor, weight: similarity(said, minutes),
    })),
    ...past.map((job, i) => ({
      value: (what === 'time' ? job.actual : job.tokens) * (estimate / job.estimate) * (factor / paceFactor(job)[what]),
      weight: 4 * (job.model === pace.model && job.effort === pace.effort ? 2 : 1)
        * similarity(job.estimate, estimate) * 0.98 ** (past.length - 1 - i),
    })),
  ]
}

/**
 * The time by which the job should be done. Claude's estimate is corrected by how such estimates went
 * before, and narrowed by how fast the steps go. When the time passes, a later one is taken from the jobs
 * that also ran longer. It changes only with a new estimate, a new step or when it runs out, and holds
 * still in between.
 */
export const forecast = (job: Job, past: readonly FinishedJob[], now: number) => {
  const said = job.estimates.at(-1)
  if (said === undefined) return null
  const finished = job.total > 1 && job.step > 1 && job.stepAt > job.startedAt ? (job.step - 1) / job.total : 0
  const elapsed = finished > 0 ? Math.max(0, job.stepAt - said.at) : 0
  let samples = samplesFor(past, said.length, job, 'time')
  if (finished > 0) {
    // The pace of the steps names a length of its own: worth little early on, a lot near the end.
    const paced = (job.stepAt - job.startedAt) / finished, spread = 0.4 + (0.5 * (1 - finished)) / finished
    samples = samples.map(({ value, weight }) => {
      const off = Math.log((said.at - job.startedAt + value) / paced) / spread
      return { value, weight: weight * (Math.exp(-0.5 * off * off) + 1e-6) }
    })
  }
  const open = samples.filter(s => s.value > elapsed)
  const first = Math.max(open.length > 0 ? quantile(open, COVERAGE) : elapsed * 1.5, elapsed + 10_000)
  let limit = first
  while (said.at + limit < now) {
    const longer = quantile(samples.filter(s => s.value > limit * 1.02), 0.5)
    limit = Math.min(limit * 2, Math.max(limit * 1.25, longer))
  }
  const tokens = quantile(samplesFor(past, said.length, job, 'tokens'), COVERAGE)
  // Tokens grow with time, so a job that runs long gets more of both.
  return { doneBy: said.at + limit, late: limit > first, tokens: said.tokens + tokens * (limit / first) }
}

const timeOfDay = (time: number) => {
  const date = new Date(Math.ceil(time / MINUTE) * MINUTE)
  return `${String(date.getHours()).padStart(2, '0')}:${String(date.getMinutes()).padStart(2, '0')}`
}
const roundTokens = (n: number) =>
  n >= 995_000 ? `${decimal((Math.ceil(n / 1e5) / 10).toFixed(1))}M`
  : `${n >= 20_000 ? Math.ceil(n / 1e4) * 10 : Math.max(1, Math.ceil(n / 1e3))}k`

/** What follows the work's name on the spinner line: `▰▰▱▱ 3/4 · by 22:38 · up to 60k tokens`. */
export const spinnerSuffix = (job: Job, past: readonly FinishedJob[], now: number): string => {
  const parts: string[] = []
  if (job.total > 1) {
    const blocks = Math.min(job.total, 10)
    const filled = Math.max(0, Math.min(blocks, Math.round(((job.step - 1) / job.total) * blocks)))
    parts.push(`${'▰'.repeat(filled)}${'▱'.repeat(blocks - filled)} ${job.step}/${job.total}`)
  }
  const expected = forecast(job, past, now)
  if (expected !== null) {
    parts.push(`${expected.late ? text().longer : ''}${text().by(timeOfDay(expected.doneBy))}`, text().tokens(roundTokens(expected.tokens)))
  }
  return parts.join(' · ')
}

/** Of 1,829 past jobs that were still running after 30 seconds, half went on for more than 2.6 minutes. */
const UNTOLD_AFTER = 30_000

/** Said to Claude once, when a job goes on and the person still sees no time for it. */
export const untoldNote = (job: Job, now: number): string | null =>
  job.estimates.length > 0 || now - job.startedAt < UNTOLD_AFTER ? null
  : 'The user cannot see yet when this job will be done. If it needs more than another minute or two, call '
    + '`mcp__showtime__progress` with your next tool call: `work`, `step`, `total` and the `minutes` left.'

/** Said to Claude once, when the minutes it gave are up. It is asked for a new estimate, never to hurry. */
export const overdueNote = (job: Job, now: number): string | null => {
  const said = job.estimates.at(-1)
  if (said === undefined || now - said.at < said.length) return null
  const minutes = (length: number) => Math.max(1, Math.round(length / MINUTE))
  return `The ${minutes(said.length)} minutes you gave this job are up (${minutes(now - job.startedAt)} min so far). `
    + 'Keep the scope and the quality; just give `progress` a fresh `minutes` for what is left.'
}

/** The estimates of a job that is done, with what became of them. One the person wrote after is left out: the job may have grown. */
export const finishedJobs = (job: Job, now: number): FinishedJob[] =>
  job.estimates.filter(said => said.at > job.interruptedAt).map(said => ({
    at: said.at, estimate: said.length, actual: Math.max(1000, now - said.at), tokens: Math.max(1, job.tokens - said.tokens),
    model: job.model, effort: job.effort,
    steps: job.steps.filter(([, , at]) => at >= said.at - 1000)
      .map(([step, total, at]) => [step, total, Math.max(0, at - said.at)] satisfies Job['steps'][number]),
  }))

export const PROGRESS_TOOL = {
  description: 'Shows your progress on the terminal\'s spinner line, where the user looks to see how far a job is and when '
    + 'it will be done. Call it when you start a job that will likely take over three minutes, and again as you enter each '
    + 'new stage; send it in the same block as your next tool call, so it costs no extra round trip. The user sees only the '
    + 'line, so do not repeat it in text. Never cut scope or quality to meet the time.',
  inputSchema: {
    type: 'object',
    properties: {
      work: { type: 'string', description: 'What you are doing now, two to five words, in the user\'s language' },
      step: { type: 'integer', minimum: 1, description: 'The stage you are entering' },
      total: { type: 'integer', minimum: 1, description: 'How many stages the job has' },
      minutes: {
        type: 'number', exclusiveMinimum: 0,
        description: 'Your honest best guess of the minutes left in the whole job. Give it at the start, and again only '
          + 'when it has clearly changed. It is corrected from past jobs, model and effort, so do not pad it.',
      },
    },
    required: ['work'],
  },
} as const
