# README screenshots

Captured on macOS 27.2.1, Apple silicon, using the native editors from
[`75b8dfa`](https://github.com/jmpijll/slightshot/tree/75b8dfa51ce431c822c843730cd2e53b6a4c3e5b).
A local Swift test fixture opened each window and drove its controls.
ScreenCaptureKit captured only that window at 2× resolution, without the
desktop or pointer. The captures are encoded as WebP for the README.

- [Capture](capture.webp) shows `OverlayView` with a 1000 × 560 point input
  from [Sarmat Batagov’s photo of Alpe di Siusi](https://unsplash.com/photos/wooden-huts-on-golden-meadow-bpWilHprnHg)
  under the [Unsplash License](https://unsplash.com/license). Automated mouse
  events selected 810 × 434 points. The fixture entered “Meet here at 7”
  in the text tool and dragged the white arrow to the cabin.
- [Recording](recording.webp) shows `VideoEditorWindow` playing a local
  eight-second sample of a fictional elevation profile. The fixture set the
  trim fields to 1 and 7 seconds, added the arrow and text for seconds 3–6
  through the editor’s review controls, and paused at 5 seconds. The dotted
  outline shows which annotation is selected.
