# Roslyn Bridge docs guidelines

Pages under `docs/src` are the user guide. They are written for people who install the bridge and use it through their agent, not for agents or devs.

- Describe what the user installs, configures and asks for, and what the tools return.
- Never mention source files, types, internals, tests or planned work.
- When a limit matters to callers, say what happens past it.
- Keep `docs/src/llms.txt` in sync with the tool contracts.
- Add every new page to `docs/src/SUMMARY.md`. The build skips a page missing from it.
- Put `<` in inline code or a code block, because Markdown reads `<name>` as an HTML tag.
- Expand uncommon abbreviations on first use.
