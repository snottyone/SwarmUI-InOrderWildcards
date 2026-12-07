# In-Order Wildcards for SwarmUI

One new prompt tag: **`<inorder:name>`** - and its list form **`<inorder:a|b|c>`** (see [Lists](#lists)).

It works like `<wildcard:name>`, except it doesn't pick a random line: each generation takes the **next** line of the file - top to bottom, and back to the top after the last one.

**Wildcards inside those lines stay random.** That's the point: if you keep whole prompts in a wildcard file (one prompt per line, each full of `<wildcard:...>` tags), `<inorder:MyPrompts>` goes through the prompts one by one with Generate Forever, and every prompt still gets fresh random picks for its own wildcards.

SwarmUI's own "Wildcard Seed Behavior: Index" can't do this: it switches *every* wildcard in the prompt to index mode, so the inner wildcards stop being random.

## Use

- Put `<inorder:MyPrompts>` in the prompt (same file names as `<wildcard:...>`, eg `<inorder:Prompts/Fantasy>`) and use Generate Forever (or Images = N).
- Stop and start again: it carries on where it left off.
- **`<inorder:MyPrompts,start=12>`** jumps to line 12 of the file - once, when you add `start=` or change its number. After that it carries on, even though `start=12` is still in the prompt. Take it out by hand when you don't need it any more, or change the number to jump again (eg to redo a prompt you just fixed).

- **`<inorder:MyPrompts, start=6, repeat>`** repeats line 6 with every image (its wildcards still random).
- **`<inorder:MyPrompts, start=35, repeat=62>`** goes through lines 35 to 62 and starts again at 35. Stop and start again with it still in the prompt: it carries on inside the range where it stopped.
- **`<inorder:MyPrompts, repeat=65>`** (no `start=`) repeats line 65, wherever the file stood. `repeat` alone repeats the line it's at now.
- Short forms: `s=6`, `r`, `r=62` - eg `<inorder:MyPrompts, s=35, r=62>`.
- The prompt box's suggestions know it: `<in` offers `inorder`, then the wildcard files (filtered as you type), then `>` (done), `, start=`, `, repeat` and `, repeat=`. After a number it offers `>` and the option not used yet. Typing inside a finished tag (eg `, r` before its `>`) offers the options without adding a second `>`.
- Mistakes show as a warning in SwarmUI: `repeat` on a `#` line repeats the next active line; a `repeat=` end before the start is ignored.

## Details

- Line numbers are the file's real line numbers, as your editor (or SwarmUI's wildcard editor) shows them.
- Lines starting with `#` and empty lines are skipped. Commenting a prompt out (or back in) doesn't shift anything: it's simply skipped (or used again) when its turn comes. `start=` on a `#` line starts at the next active line.
- Editing the file doesn't reset anything: the next image takes the next line after the one used last.
- The position is kept per file, on the server, shared by all sessions. A SwarmUI restart starts at the top again.
- A job takes its line when SwarmUI prepares it - also while it's still queued. If you stop (interrupt) before its picture is made, the line comes back: the next jobs redo the stopped lines first, in order, then carry on. Only a picture that was actually made uses up its line.
- The image metadata shows the line it used: `inorder_<file>`: `line 28 of 65`. Its copy icon copies the tag that redoes that line: `<inorder:Prompts/BDSM Prompts, start=28>`. A click on `line 28 of 65` opens SwarmUI's wildcard editor for that file, on line 28 with the line selected; Save reloads the wildcard as usual. The line is selected only in the normal editor: untick "Use Experimental Editor" for that (the extension leaves that box alone).
- The same `<inorder:...>` file used twice in one prompt gives the same line both times.

## Lists

For short things not worth a wildcard file: **`<inorder:red|blue|green>`** works like `<random:red|blue|green>`, but each image takes the **next** option - red, blue, green, red ...

- Options are separated like with random: `|`, or `||` if there is one. Commas belong to the option: `<inorder:a great, big bird|a small, yellow dragon>`.
- Tags inside an option stay random: `<inorder:a <wildcard:Colors> bird|a dragon>`.
- Number ranges count through: `<inorder:1-5>` gives 1, 2, 3, 4, 5. Decimals step by the last digit written: `<inorder:0.5-1.5>` gives 0.5, 0.6 ... 1.5 (`0.50-1.50`: steps of 0.01). High to low counts down. A range inside a list is used number by number in its place: `<inorder:1-3|cat>` gives 1, 2, 3, cat.
- A list is known by its text: change it and it starts again at the first option. The same list twice in one prompt gives the same option both times.
- As with files: the position is kept on the server, shared by all sessions; a SwarmUI restart starts at the first option; a stopped job gives its option back.
- No `start=` / `repeat` and no metadata line for lists.

## Install

Clone it into SwarmUI's extension folder:

```
cd SwarmUI/src/Extensions
git clone https://github.com/snottyone/SwarmUI-InOrderWildcards
```

Then restart SwarmUI (it builds the extension on start). Updates come through Server → Extensions → Update like any other extension.

Written by Claude.
