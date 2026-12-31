# Source

Third-party content, not written or maintained by the ghcp project.

- Upstream: https://github.com/EgorBo/BlazingFastDotnet
- Commit: `21b6165c2e193fbb696f3531ebc853393c2c2486`
- License: MIT, Copyright (c) 2026 EgorBo (see [LICENSE](LICENSE), copied verbatim)
- Copied: 2027-01-01
- Files: `SKILL.md` and `LICENSE`, unmodified

Where the skill's advice differs from the ghcp `AGENTS.md`, `AGENTS.md` wins. This applies in
particular to packages, automation scripts, network access and suppressed warnings.

To update, copy both files from a newer upstream commit, review the diff and record the new commit
and date here.

`.agents/skills/blazing-fast-dotnet` is a relative symlink to this directory, so the content exists
once. A Windows checkout with `core.symlinks=false` gets a plain file there instead of a directory.
