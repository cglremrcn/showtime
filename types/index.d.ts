export type Kind = 'video' | 'sound' | 'image' | 'pdf' | 'document' | 'folder'

/** A file shown in the chat. */
export type Card = {
  path: string
  name: string
  kind: Kind
  /** Bytes; 0 for a folder. */
  size: number
  modified: number
  /** Length of a video, sound or moving GIF, else 0. */
  seconds: number
  /** Pages of a PDF, else 0. */
  pages: number
  /** Bar heights of a sound, 1 to 8. */
  wave: number[]
  /** Width over height; 0 when there is no picture. */
  ratio: number
  /** The thumbnail's coarse colors: 36 x 10 points, RGB, base64. */
  colors: string
  /** What the thumbnail's files share: `<cache>.tile.png`, `<cache>.png`, `<cache>.first.jpg`. */
  cache: string
  /** The number the painter knows this thumbnail by; 0 when there is none. */
  tile: number
  /** The file as it was before, to compare with; '' when there is none. */
  before: string
}

/** The last thing the helper said about a sound. */
export type SoundState = { position: number; length: number; playing: boolean }

/** A spot the person framed in the viewer: which file, where in it, and what they wrote. */
export type Mark = {
  number: number
  path: string
  name: string
  /** null where nothing moves. */
  second: number | null
  /** Of a PDF, from 1; 0 elsewhere. */
  page: number
  /** Left, top, width, height, as fractions of the frame. */
  spot: [number, number, number, number]
  picture: string
  note: string
}

/** The file the person chose from several that Claude offered. */
export type Pick = { name: string; path: string }

/** Who does the work. Both change how long it takes. */
export type Pace = { model: string; effort: string }

/** The job under way: how long Claude said it would take, and how far it is. Times are in milliseconds. */
export type Job = Pace & {
  startedAt: number
  estimates: { at: number; length: number; tokens: number }[]
  step: number
  total: number
  stepAt: number
  /** When each step began: [step, total, time]. */
  steps: [number, number, number][]
  /** What Claude is doing, in a few words. */
  work: string
  tokens: number
  /** Background tasks that have not reported back. */
  background: string[]
  done: boolean
  /** The last time the person wrote during the job. The job may have grown, so earlier estimates do not count. */
  interruptedAt: number
}

/** An estimate and how long the job really took. The forecast learns from these. */
export type FinishedJob = Pace & {
  at: number
  estimate: number
  actual: number
  tokens: number
  steps?: [number, number, number][]
}

declare module 'claude-code' {
  interface PluginState {
    showtime: {
      cards: Shaped<Record<string, Card>>
      sounds: Record<string, SoundState>
      speed: number
      /** Path of the compiled helper; '' until it is ready. */
      helper: string
      marks: Mark[]
      picks: Pick[]
      /** Pasted pictures by number: `[Image #15]` is `15`. */
      pasted: Record<string, string>
      /** What sits in the message box: `#19` for a pasted picture, else a path. */
      draft: string[]
      job: Shaped<Job | null>
      finished: FinishedJob[]
    }
  }
}
