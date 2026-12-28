# Credits

ShareX Linux exists because of the people who made ShareX.

## Original application

**ShareX** is created and maintained by the ShareX Team, led by
[Jaex](https://github.com/Jaex) and [McoreD](https://github.com/McoreD), with many
[contributors](https://github.com/ShareX/ShareX/graphs/contributors).
Copyright (c) 2007-2026 ShareX Team, GPL-3.0. Project: <https://github.com/ShareX/ShareX>

The application, user interface, editors, tools and uploaders in `vendor/` are their work.

## Linux port

- **[derycktheaiguy](https://github.com/derycktheaiguy)**: port author and maintainer.
- **Claude** (AI model by Anthropic): wrote much of the port's code, tests and documentation, under
  the maintainer's direction.

The port adds the Linux platform layer: X11 and desktop portal capture, global shortcuts,
recording, secret storage and desktop integration. Files changed from upstream are listed by
`git diff 0b5217a -- vendor`, where commit `0b5217a` holds the
ShareX 22.5.0 source. The only differences from upstream in that commit are in `ShareX.OCR`, which
had already been adapted for Linux.

This is an unofficial port. It is not affiliated with or endorsed by the ShareX Team, who publish
their own Linux builds at <https://github.com/ShareX/DevBuilds/releases>. Please report problems with
this port to this repository, not to the ShareX project.
