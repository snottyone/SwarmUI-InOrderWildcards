# In-Order Wildcards for SwarmUI

One new prompt tag: **`<inorder:name>`**

It works like `<wildcard:name>`, except it doesn't pick a random line: each generation takes the **next** line of the file - line 1, line 2, line 3 ... and back to line 1 after the last one.

**Wildcards inside those lines stay random.** That's the point: if you keep whole prompts in a wildcard file (one prompt per line, each full of `<wildcard:...>` tags), `<inorder:MyPrompts>` goes through the prompts one by one, and every prompt still gets fresh random picks for its own wildcards.

SwarmUI's own "Wildcard Seed Behavior: Index" can't do this: it switches *every* wildcard in the prompt to index mode, so the inner wildcards stop being random.

## Use

- Put `<inorder:MyPrompts>` in the prompt (same file names as `<wildcard:...>`, eg `<inorder:Prompts/Fantasy>`).
- Set Images to the number of lines, or use Generate Forever - each image takes the next line.
- Other wildcards in the prompt, outside the tag, behave as always.

Details:
- The position is kept per file, on the server, shared by all sessions. It starts at line 1 again after a SwarmUI restart, or when the file's lines change (after a wildcard refresh).
- The same `<inorder:...>` file used twice in one prompt gives the same line both times.
- The image metadata shows which line was used (`inorder_<file>`: "line 3 of 12").
- Lines that are empty or start with `#` don't count, just like in normal wildcards.

## Install

Clone it into SwarmUI's extension folder:

```
cd SwarmUI/src/Extensions
git clone https://github.com/snottyone/SwarmUI-InOrderWildcards
```

Then restart SwarmUI (it builds the extension on start). Updates come through Server → Extensions → Update like any other extension.

Written by Claude.
