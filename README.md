<p align="center">
  <img src="docs/showtime.webp" width="100%" alt="Claude Code in Windows Terminal hands over a teaser, two posters, a program and a tune, and they appear as cards with real thumbnails. The posters open side by side and one is picked, the PDF scrolls, the tune plays in the message. In the teaser one letter of a marquee stays dark; it is framed with a note, the line above the message box says by when Claude will have fixed it, and the new version is compared with the old one.">
</p>

# Showtime

Claude finishes a video, a chart or a voice-over and hands you a path. Showtime puts the thing itself in the chat, in Windows Terminal.

- **Real thumbnails.** Files Claude gives you become cards with the actual picture: videos, images, SVGs, the first page of a PDF. Click one and it opens over the terminal; Esc brings you back.
- **Sound plays in the message.** Press the card to play, click the waveform to jump.
- **Before and after.** When Claude changes a file it has shown you, its card says *new*. Open it, and a line that follows your mouse separates the old version from the new one. Videos run in step.
- **Point instead of describing.** Drag over the part of a video or page that looks wrong, type a note, press Enter. It lands in your message, and Claude gets the frame, the second and the spot.
- **Side by side.** Pictures that came in one message open next to each other, yours as well. If Claude offers Poster A and Poster B, press the one you like: `[Picked: Poster B]` is in your message.
- **Your files too.** Paste a screenshot, drag in a picture, paste a path. The preview is there before you hit Enter.
- **"When will it be done?"** During a long job the spinner line says what Claude is doing, which step it is on and by when it should be finished. The time comes from a small statistical model that starts from my past jobs and learns from yours:

  `Cutting the film · ▰▰▱▱ 3/4 · by 22:38 · up to 60k tokens`

## Install

You need Windows, [Windows Terminal](https://aka.ms/terminal) 1.22 or newer and Claude Code. I run it on Windows 11 with Claude Code 2.1.358.

```
/plugin install showtime --marketplace cglremrcn/showtime
```

That is all. There is no ffmpeg, Python or Node to install next to it.

## The viewer

<p align="center"><img src="docs/viewer.jpg" width="100%" alt="The viewer fills the terminal's window: a video cut in two by a line, the earlier version on the left, the new one on the right, with a switch for before, compare and after at the top"></p>

| Key | |
| --- | --- |
| Space | play, pause |
| ← → | 3 seconds back, forward; in a PDF, a page (the wheel scrolls) |
| B | before and after, or pictures side by side |
| Enter | pick this one of the pictures Claude offered |
| , . | one frame back, forward |
| + − | speed, 0.5x to 2x |
| ↑ ↓, M | volume, mute |
| Shift + ← →, N, P | next and previous file of the message |
| Ctrl + wheel, + or − | zoom; then drag or scroll to move around |
| Double-click a picture | zoom in, and out again |
| I, or just drag | mark a spot and write a note (zoomed in: press I first) |
| C | copy the frame or page with its name |
| F, or double-click a video | full screen |
| O | open with its own program |
| Esc | back to the terminal |

## About that finish time

Nobody can tell how long a job will take, so Showtime does not claim to. Claude says how long it expects to need, and the mod corrects that by how such estimates turned out before, by the model, the effort and the pace of the steps.

I tried it on about 2,000 of my own past jobs. Guessing the exact length was hopeless: within 25% one time in eight. Asking "by when" went better. In a blind test on 64 of those jobs, 84% were done before the time shown. The price is that the time is generous: the typical job needed a quarter of it. Your copy starts with how much each model and effort slows a job down, taken from all 2,000, and with how far off the estimates were, taken from the 64. Then it learns from every job you finish, and yours weigh more than mine.

Claude is never told to hurry. If a job goes on and Claude has not said how long it will take, it is asked once, after half a minute. When its minutes are up, it is asked for a new estimate and to keep the scope as it is. If you would rather not have the line, turn off *Finish time* in the plugin's settings.

## How it works

Windows Terminal can draw pictures, but Claude Code does not use that on Windows. So the mod leaves a tile of 18 × 5 cells in the message, and a small helper paints the thumbnail over it.

To know where, the helper reads the screen. Each cell of a tile holds a block character in the same color as its background, so you see a plain patch, but which character it is spells one bit. A row spells 18: the tile's number, the row's number and a checksum. That survives scrolling, resizing and Claude Code redrawing whatever it likes.

The helper is [C# source in this repository](helper). Your machine compiles it once per version with the compiler that is part of Windows; no binary is downloaded. It starts when the first card appears, does nothing while no card is on the screen, and ends with Claude Code. On my laptop a picture takes 10 to 60 ms, a PDF or a video 0.1 to 0.2 seconds, and the helper sits at around 30 MB until you open the viewer.

PDF pages come from the renderer that is part of Windows, in a process that ends with the document. SVGs are drawn by a small reader of my own. I held 31 of them next to Chrome until I could not tell the two apart; one that it cannot draw exactly, such as a drawing with a web page inside, keeps a plain card.

## What it looks at

Everything stays on your computer; neither the mod nor the helper makes a network request.

- The text on the terminal's screen, to find its own tiles.
- The clipboard, at the moment you paste a picture.
- Which picture is selected in the folder window behind the terminal, at the moment you drag one in. Claude Code does not tell a mod which file that was.
- Which folders are open in Explorer, when you press *Open folder*, so that an open one comes to the front.
- The files that you or Claude mention. Thumbnails are kept in the plugin's data folder for a week.
- To compare versions, it keeps a copy of the pictures, videos and PDFs it has shown in the same folder: at most 200 MB, for three days. If you would rather not have that, turn off *Compare versions* in the plugin's settings.

## Not yet

- **macOS and Linux.** The finish time works there, the cards do not. They are next.
- **Other terminals on Windows** get block characters instead of pictures. The viewer works.
- The first video you open in a session takes about half a second to appear.

The interface speaks English, and Turkish if your Claude does.

## Working on it

```
claude plugin validate .
claude plugin test .
claude --plugin-dir .
```

MIT
