# Pull request review evidence

Every pull request must include a screenshot or short video that shows what the
implemented change does or how to use it. Attach or embed the image or video
directly in the GitHub PR description or review comments so a reviewer can
assess the behavior without downloading a build.

- Capture the working application. Show the relevant interaction and result;
  use a before/after sequence or video when one still image cannot explain it.
- Include evidence for each platform whose visible behavior changes. Identify
  the platform and the source commit used for the capture.
- Native application windows driven by automated review fixtures are acceptable;
  label fixture inputs and automated interaction clearly. Mockups and generated
  illustrations are not evidence that the feature works.
- For internal changes, show the relevant measured or validation result. For
  documentation changes, show the rendered content that changed.
- Keep captures focused and free of personal information. Attach images and
  videos directly to the GitHub PR (do **not** commit binary screenshots,
  videos, logs, or ad-hoc capture scripts into `docs/review/` or elsewhere in
  git). Temporary CI artifacts alone do not provide a lasting review record.
- Do **not** compile review harnesses, demo recorders, or smoke-test entry points
  into the shipping macOS or Windows application binaries. Automated review
  fixtures and smoke tests must live in dedicated test or smoke targets
  (for example, `Tests/SlightshotTests` or `Windows/Slightshot.SmokeTests`).

Run the checks appropriate to the change and describe them separately from the
visual evidence. A screenshot is useful for review but does not replace tests.
