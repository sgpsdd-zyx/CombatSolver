# Upstream

This repository vendors neat-freak **4.0.0** from commit `1cff16da300db915032a213b28bc7fbe91784986`, updated on 2026-12-01. The installation includes the skill entry point, four references, the inventory script, and the upstream MIT license. [Upstream source](https://github.com/KKKKhazix/khazix-skills/tree/1cff16da300db915032a213b28bc7fbe91784986/neat-freak) · [License](LICENSE)

The project loads this copy from `.agents/skills/`. On upgrade, preserve these local adaptations.

- The upstream compatibility note lives under `metadata` to match the Codex skill validator.
- The inventory script skips `.local`, `.godot`, `bin`, and `obj` when listing and counting Markdown files.
- The verification reference covers scoped worktree removal and retention of branch refs, release packages, and publication records. [Cleanup procedure](references/verification.md#清场之前)
