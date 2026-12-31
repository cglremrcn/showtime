const en = {
  image: (n: string | number) => `Image ${n}`,
  mark: (n: string | number) => `Mark ${n}`,
  page: (n: number) => `page ${n}`,
  pages: (n: number) => (n === 1 ? '1 page' : `${n} pages`),
  picked: 'Picked',
  changed: 'new',
  folder: 'folder',
  openFolder: 'Open folder',
  portrait: 'portrait',
  landscape: 'landscape',
  square: 'square',
  more: (n: number) => `and ${n} more files`,
  gone: (name: string) => `${name} is gone`,
  failed: (name: string) => `Could not open ${name}`,
  by: (time: string) => `by ${time}`,
  longer: 'running long, ',
  tokens: (n: string) => `up to ${n} tokens`,
  decimal: '.',
}

const tr: typeof en = {
  image: n => `Görüntü ${n}`,
  mark: n => `İşaret ${n}`,
  page: n => `${n}. sayfa`,
  pages: n => `${n} sayfa`,
  picked: 'Seçim',
  changed: 'yeni',
  folder: 'klasör',
  openFolder: 'Klasörü aç',
  portrait: 'dikey',
  landscape: 'yatay',
  square: 'kare',
  more: n => `ve ${n} dosya daha`,
  gone: name => `${name} artık yerinde değil`,
  failed: name => `${name} açılamadı`,
  by: time => `en geç ${time}`,
  longer: 'uzadı, ',
  tokens: n => `en çok ${n} token`,
  decimal: ',',
}

let current = en

/** `language` is Claude Code's own setting, such as "turkish". Anything unknown gets English. */
export const useLanguage = (language: unknown) => {
  current = typeof language === 'string' && /^(tr\b|t[uü]rk)/i.test(language) ? tr : en
}
export const text = () => current
export const languageCode = () => (current === tr ? 'tr' : 'en')

/** 1.5 as the language writes it. */
export const decimal = (value: number | string) => String(value).replace('.', current.decimal)
export const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(Math.floor(seconds % 60)).padStart(2, '0')}`
