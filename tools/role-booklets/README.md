# Print four role booklets

Open [index.html](index.html) in a browser from a local checkout. Keep the folder together. The picker works offline without a build or server.

1. Choose four roles in reading order, across the top row and then the bottom row. Repeats are allowed. **Repetir o primeiro nos quatro** fills the sheet with the first choice.
2. Save the resulting address to reproduce that sheet. The four names after `?roles=` are the [SVG file names](roles/) without extensions. For example, append `?roles=aldeao,aldeao,lobisomem,raposa` to the local page address.
3. Choose **Imprimir A4**. Check for two pages, then save as PDF or print one sheet. Use A4 portrait at 100%, double-sided on the long edge. Disable fitting, borderless enlargement, headers and footers.
4. Cut on the solid lines on the interior side. Turn each card until the words are upright, then fold the left page over the right along the dashed line. Each closed booklet measures 63 × 94 mm.

Use the same paper, feed and print settings throughout. Check one folded sheet before a large run. A saved PDF preserves the rendering if you change browsers or machines.

## Editing the designs

Each file under [roles](roles/) is one upright 126 × 94 mm spread. [cover.svg](cover.svg) is the common 63 × 94 mm cover. Text is editable, with explicit line positions and widths in tenths of a millimetre. Rebalance the lines and their `textLength` values together when changing copy. The preferred typefaces are Georgia and Arial. Font substitution can change the appearance.

Keep identifying details roughly 12 mm from the opening edges, 9 mm from the top and bottom and 5 mm from the spine. Add new file names and Portuguese labels to the role list in [print.js](print.js). Check the [game rules](../../docs/domain/game-rules.md) and [moderator instructions](../../docs/contracts/moderator-interaction.md) before changing role guidance.

[style.css](style.css) owns the cut marks, fold and rotation. The calibrated reverse grid begins at 10.5 mm from the left and 18 mm from the top. On a different printer, adjust only the reverse grid if needed. The uncorrected origin is 11 mm from the left and 19 mm from the top. Moving the reverse grid up moves the artwork right on the closed booklet.

## Quick check

Open the default sheet, change a single role, repeat the first role, then reload. Check the four previews and the ordered address agree. Confirm the PDF has four interiors and four identical covers on two A4 pages. A missing artwork file or an invalid list such as `?roles=feiticeira,raposa` must prevent printing a misleading set. Use **Repor** to return to the initial selection.
