import type { LabeledCard } from './draw'

/** Work that goes on after the hook that asks for it. */
export type Errand =
  | { kind: 'cards'; messages: string[] }
  | { kind: 'own cards'; message: string }
  | { kind: 'draft'; message: string; justPasted: boolean }
  | { kind: 'sounds'; cards: LabeledCard[] }
  | { kind: 'wake' | 'redraw' }
  // Presses. The engine gives up on one that takes ten seconds, and a busy computer can need longer than that.
  | { kind: 'view'; message: string; items: LabeledCard[]; index: number; offered: boolean }
  | { kind: 'open'; path: string; inFolder?: boolean }
  /** `path` opens with its own program when the helper cannot play it. */
  | { kind: 'sound'; command: string[]; path: string }

let run: (errand: Errand) => void = () => undefined

/** Bound to the session's own `$` when it starts. A message's stops working when the message leaves the screen. */
export const runErrandsWith = (how: (errand: Errand) => void) => { run = how }

export const later = (errand: Errand) => run(errand)
