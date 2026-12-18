# Agent guide

Start with [README.md](README.md) for the project overview,
[docs/specification.md](docs/specification.md) for observable behavior, and
[docs/development.md](docs/development.md) for build and test commands.
The [user guide](docs/user-guide.md) describes the desktop and CLI workflows.
Keep the relevant documentation in sync with behavior changes.

## Repository map

- `include/` and `src/`: public API, library implementation, and generic firmware
  (`src/main.cpp`). The library manifest excludes the firmware entry point.
- `tests/`: host-side C, C++, and Python tests, plus hardware smoke-test firmware
  under `tests/hardware/`. Desktop USB tests are in `desktop/OscForge.Usb.Tests/`.
- `proto/`: USB protocol schema and Nanopb options. `src/proto/` and
  `tools/generated/proto/` are generated; regenerate them with the command in
  the development guide when changing the schema.
- `desktop/`: desktop application and USB client library.
- `tools/`: serial client, OSCQuery diagnostic receiver, and example configs.
- `examples/`: sketches for library consumers.

Keep test entry points out of `src/` and the published library. The default
PlatformIO environment builds the generic firmware; the separate Vector3
environment selects its entry point from `tests/hardware/`.
