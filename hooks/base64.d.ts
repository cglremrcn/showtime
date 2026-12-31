// The engine has these two; not every version of TypeScript knows them yet.
interface Uint8ArrayConstructor { fromBase64(text: string): Uint8Array<ArrayBuffer> }
interface Uint8Array<TArrayBuffer extends ArrayBufferLike> { toBase64(): string }
