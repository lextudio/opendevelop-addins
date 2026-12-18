# firefox-debugadapter (vendored)

A verbatim copy of the npm package `firefox-debugadapter` 2.15.0: the standalone Debug Adapter Protocol server of
[Debugger for Firefox](https://github.com/firefox-devtools/vscode-firefox-debug), MIT licensed (see `LICENSE`).
The Firefox Debugger add-in runs `adapter.bundle.js` with Node to debug pages in Firefox-family browsers (`"type": "firefox"`
launch configurations); `launcher.bundle.js`, `mappings.wasm` and `terminator/` are loaded by it.

- Source: https://registry.npmjs.org/firefox-debugadapter/-/firefox-debugadapter-2.15.0.tgz
- Integrity: `sha512-Vr0I5dOXKq3S+GIlQRrWytYyfR9REjD+LmkVd1kenmBFsWFoWaPKF69lXtWQFPxsmfdjzsUDSt3uMTzN0+Njmw==`
- Files: every file of the package, unchanged; only this note was added.

To update, run `npm pack firefox-debugadapter@<version>`, check its integrity against `npm view firefox-debugadapter@<version>
dist.integrity`, replace these files with the package's contents, and update this note.
