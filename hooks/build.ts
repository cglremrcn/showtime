import type { EngineInterface } from 'claude-code'

const DOTNET = 'C:\\Windows\\Microsoft.NET\\Framework64\\v4.0.30319'
const SOURCES = [
  'Bitmaps', 'Gif', 'MediaReader', 'Native', 'Painter', 'Pdf', 'Preview', 'Program', 'Scaler', 'Service', 'Sixel', 'Sounds',
  'Strings', 'Svg', 'Svg.Effects', 'VideoLevels', 'Viewer', 'Viewer.Choices', 'Viewer.Compare', 'Viewer.Controls', 'Viewer.Marks', 'Viewer.Pages', 'Viewer.Zoom',
]
/** Windows' own PDF renderer. A Windows without these files gets a helper that leaves PDFs alone. */
const PDF = [
  '/define:PDF',
  ...['System.Runtime', 'System.Runtime.WindowsRuntime'].map(name => `/r:${DOTNET}\\${name}.dll`),
  ...['Data', 'Foundation', 'Storage'].map(name => `/r:C:\\Windows\\System32\\WinMetadata\\Windows.${name}.winmd`),
]

/** A short name for a text; the same text always gets the same one. */
export const shortHash = (value: string) => {
  let a = 0xdeadbeef, b = 0x41c6ce57
  for (let i = 0; i < value.length; i++) {
    a = Math.imul(a ^ value.charCodeAt(i), 2654435761)
    b = Math.imul(b ^ value.charCodeAt(i), 1597334677)
  }
  return (a >>> 0).toString(36) + (b >>> 0).toString(36)
}

let building: Promise<string> | undefined
/**
 * Compiles the helper from the source in this plugin, once per version, with the C# compiler that is part of
 * Windows. Answers its path, or '' when that fails; cards then still work, without pictures.
 */
export async function buildHelper($: EngineInterface, folder: string): Promise<string> {
  building ??= build($, folder)
  return building
}

async function build($: EngineInterface, folder: string): Promise<string> {
  const from = `${$.plugin.root}\\helper`
  const files = SOURCES.map(name => `${from}\\${name}.cs`)
  try {
    const code = await Promise.all(files.map(file => $.fs.read(file)))
    const helper = `${folder}\\showtime-${shortHash(code.join(''))}.exe`
    if (await $.fs.exists(helper)) return helper
    // Half black, half white: the viewer plays it once to see whether the graphics driver washes video out.
    await $.fs.copy(`${from}\\levels.mp4`, `${folder}\\levels.mp4`).catch(() => undefined)
    const draft = `${folder}\\showtime-${crypto.randomUUID()}.exe`
    const compile = (more: string[]) => $.process.run([
      `${DOTNET}\\csc.exe`, '/nologo', '/target:winexe', '/optimize+', '/platform:x64', '/codepage:65001', `/out:${draft}`,
      ...['System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Xaml', 'System.Xml', 'System.Xml.Linq'].map(name => `/r:${name}.dll`),
      ...['PresentationFramework', 'PresentationCore', 'WindowsBase'].map(name => `/r:${DOTNET}\\WPF\\${name}.dll`),
      ...more, ...files,
    ], { timeoutMs: 60_000 })
    let { exitCode, stdout } = await compile(PDF)
    if (exitCode !== 0) ({ exitCode, stdout } = await compile([]))
    if (exitCode !== 0) {
      $.ui.log(`showtime: the helper did not compile: ${stdout.slice(0, 400)}`, { to: 'debug' })
      return ''
    }
    // Another session may have been first; then its copy is used.
    await $.fs.rename(draft, helper).catch(() => $.fs.remove(draft).catch(() => undefined))
    return await $.fs.exists(helper) ? helper : ''
  } catch (error) {
    $.ui.log(`showtime: no helper: ${String(error)}`, { to: 'debug' })
    return ''
  }
}
