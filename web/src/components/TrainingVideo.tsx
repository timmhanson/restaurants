import { useRef, useState } from 'react'
import { track } from '../api/tracker'
import videoUrl from '../assets/help/how-it-works.mp4'
import posterUrl from '../assets/help/how-it-works.jpg'
// no-inline: a captions track must be a file of its own; a short one would otherwise be folded into the script.
import captionsUrl from '../assets/help/how-it-works.vtt?url&no-inline'

/**
 * The two-minute tour of how the site works, played here in the page: a picture with one large Play button until it
 * is pressed, then the browser's own player (pause, sound, captions, full screen). Nothing of the film is fetched
 * until Play (preload "none"), so a welcome screen costs nobody the download.
 *
 * The film is made by tools/training-video from the made-up group in the local test copy, so no real guest or
 * restaurant is in it. When a screen it shows changes, make it again there and replace the three files it imports.
 */
export default function TrainingVideo({ where, note }: { where: string; note?: string }) {
  const video = useRef<HTMLVideoElement>(null)
  const [started, setStarted] = useState(false)
  const [failed, setFailed] = useState(false)

  const play = () => {
    setStarted(true)
    setFailed(false)
    // The button's own click is in the interaction log by its label; playing needs nothing more.
    void video.current?.play().catch(() => undefined)
  }

  return (
    <figure className="training-video">
      <div className="training-video-frame">
        <video
          ref={video}
          src={videoUrl}
          poster={posterUrl}
          controls={started}
          playsInline
          preload="none"
          aria-label="How Next One On Us works, a two-minute tour"
          onEnded={() => track('Click', 'Watched the two-minute tour to the end', where)}
          onError={() => started && setFailed(true)}
        >
          <track kind="captions" srcLang="en" label="English" src={captionsUrl} />
        </video>
        {!started && (
          <button type="button" className="training-video-play" onClick={play} aria-label="Play the two-minute tour">
            <span className="training-video-play-icon" aria-hidden="true" />
            <span className="training-video-play-text">Play the two-minute tour</span>
          </button>
        )}
      </div>
      {failed
        ? <figcaption className="training-video-note" role="alert">The tour would not play here. Check your connection and <button type="button" className="btn-link" onClick={play}>try again</button>.</figcaption>
        : <figcaption className="training-video-note muted small">Two minutes, with sound. Captions are under the player’s CC button.{note ? ` ${note}` : ''}</figcaption>}
    </figure>
  )
}
