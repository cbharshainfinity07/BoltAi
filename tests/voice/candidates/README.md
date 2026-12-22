# Wake words being tried out

The hard voice test scores these against the one Bolt uses. Like `agent/models/hey_bolt.onnx`, they were trained partly on
non-commercial data, so they are **not** under the GPL: they're shared under CC BY-NC-SA 4.0, for non-commercial use only.

- `soft_c` (2026-12-22): trained with a softer "l", as many Indian English speakers say "Bolt", and taught that "Hey" or "Bolt" alone is not enough.
- `noise_d` (2026-12-22): like `soft_c`, plus 754 more voices, with crowds talking, fans and traffic in the background.
