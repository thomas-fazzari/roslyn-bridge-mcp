# Roslyn Bridge docs guidelines

Pages under `docs/src` are the user guide, for people who install the bridge and use it through their agent. `docs/src/llms.txt` is the reference that their agents read.

- Describe what the user installs, configures and asks for, and what the tools return. Leave out source files, types, internals, tests and planned work.
- When a limit matters to callers, say what happens past it.
- Keep `docs/src/llms.txt` in sync with the tool contracts. It must stand on its own, because an agent may read no other page.
- Add every new page to `docs/src/SUMMARY.md`. The build skips a page missing from it.
- Put `<` in inline code or a code block, because Markdown reads `<name>` as an HTML tag.
- Expand uncommon abbreviations on first use.
