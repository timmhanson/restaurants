# The two-minute tour

The film people are asked to play on their welcome screen and find again under Help
(`web/src/components/TrainingVideo.tsx`, which imports `web/src/assets/help/how-it-works.mp4`, its poster and its
captions). It is made here, from the site itself, with nothing to install: the Chrome and the voice already on a Mac,
Node, and Swift (Xcode's command-line tools).

Everything in it is the made-up group in the local test copy (Lakeside Restaurants, `.localdev/demo_seed.py`), signed
in as its made-up administrator. **Never make it from the live site**: a film is a picture of the site, and the live
one has real guests in it.

## Making it again

When a screen it shows has changed, or the words should:

```bash
# the local site running (API on 5298, web on 5173), then, in tools/training-video:
node narrate.mjs      # speaks narration.json, lays it out over exactly two minutes, writes the captions
node capture.mjs      # enters one made-up guest's card on the local site and photographs each step
node render.mjs       # draws every frame of the film (about four minutes)
swift encode.swift build/frames build/narration.wav build/how-it-works.mp4
swift check.swift build/how-it-works.mp4   # its length, size and tracks: it must say 120.000 s
node render.mjs 3.3   # one moment, for the poster: build/preview/t003.30.jpg
```

Then copy `build/how-it-works.mp4`, `build/captions.vtt` (as `how-it-works.vtt`) and the poster (as `how-it-works.jpg`)
into `web/src/assets/help/`. While working on it, `node render.mjs 25 61.5 97` draws just those moments into
`build/preview/` to look at, and `node render.mjs --from=79 --to=83` draws only those seconds' frames again after a small change to one
scene. The film is 24 MB and every new one stays in the repository's history, so make it again only when it is no
longer true.

## How it fits together

| File | What it does |
| --- | --- |
| `narration.json` | The words, scene by scene, and the words in them a picture changes on (`cues`). The film's length is here. |
| `narrate.mjs` | Speaks each line with `say`, shares the spare seconds out as pauses, and writes `build/narration.wav`, `build/timeline.json` and `build/captions.vtt`. |
| `capture.mjs` | Drives the local site in Chrome and writes `build/shots/*.jpg` and `build/shots.json`: each picture, and where the things the film points at are on it. |
| `film.html`, `film.js` | The film as a page that can draw itself at any moment (`renderAt(seconds)`). Every change of picture is tied to a line or a cue in the timeline, so the picture follows the words. |
| `render.mjs` | Photographs that page 30 times a second. |
| `encode.swift` | Frames and narration into an MP4 that starts playing before it has all arrived. |
| `check.swift` | Says what is in the finished film, and takes pictures out of it to look at what people will see. |
| `cdp.mjs`, `look.mjs` | The small Chrome driver the others use, and a way to photograph any screen of the local site. |

## Rules it keeps

- **No amounts.** What a card costs is the group's own and can change, so `capture.mjs` blurs every amount on Print
  Cards, and the words say "the price is shown before you confirm".
- **No company names** the site uses for mailing or for the assistant, like every screen a group reads. USPS may be named.
- **Positive.** The made-up guest's comment is a mild one, and the story is about bringing a guest back.
- **A better voice.** It uses the voice named in `narration.json` (Samantha, which every Mac has). A premium voice
  installed under System Settings › Accessibility › Spoken Content can be named there instead; or record the lines
  and put them in `build/lines/` in place of the spoken ones.
