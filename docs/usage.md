# Detailed usage

[README](../README.md)

## Usage

### Starting a conversion

1. Add files or a folder (or drop them on the list).
2. Choose an output folder.
3. Set the **Conditions**.
4. Press **Start**.

Changing Step 2, Step 3 or a preset uses the current file list.
Press **F5** or choose **File → Refresh file list** to see changes on the server.
Filtering a single folder reuses the list unless you include file types or subfolders that have not been scanned.

For each document, the output folder gets a Markdown file and page images (a PNG of each page as it would print).

- The settings are saved to `%APPDATA%\MarkPortO\settings.json` and come back at the next start.
- The conditions cannot be changed while a conversion runs.
- When reading the list takes a while, **Reading the files…** is shown in the middle of the window, and the window cannot be used until it ends.

### Choosing the conditions

#### Presets

**Preset**, at the top of the **Conditions**, puts in the settings of Step1 to Step3 for a purpose. They can still be changed afterwards (the name then shows "(changed)").

| Preset | For | Main settings |
|---|---|---|
| For reading (`human`) | Reading and writing in Markdown | bold and italic written, no page images, no description at the top |
| For RAG (`rag`) | Documents read by an LLM or RAG | no bold and italic, page images as comments, the description at the top, the chunks for RAG, charts as their values only |

- Both save the pictures and shapes, use **Add to the text** in Step3, use the tables of the extracted text, and leave out repeated tables.
- Step3 is turned on only when a VLM connection is chosen.
- The inputs, the output folder, the engine, the VLM connection, the kinds of file and the range of a sheet do not change.
- **Save…** saves the settings as a named preset; **Manage…** renames and deletes them (not the built-in ones).
- On the command line: `--preset human|rag|<name>`. Options given with it win.
- The preset used is in the comment at the top of the Markdown (`<!-- converter: …; preset: rag -->`).

#### The items of the conditions

The **Conditions** have a part that folds (**Kinds of file and options**: set once) and the rows of Step1 to Step3 (chosen for each run). Folded, the part shows in one line the settings that are not the usual ones.

| Where | Item | What it sets |
|---|---|---|
| Kinds of file and options | Kinds of file | The kinds of file, sub-folders, the output of a folder |
| 〃 | Extractor | Built-in, or an external command (shown when one is registered) |
| 〃 | Extraction options | The range of an Excel sheet, a file for each sheet, and so on |
| 〃 | Details of the steps | Step1: engine, DPI, bold and italic. Step2: how the page image is written. Step3: separate file, tables, repeated tables. Markdown: "About this Markdown", how tables are written, chunks for RAG |
| Rows of the steps | Step1 | Save the pictures, cut out the shapes, group nearby shapes, charts as pictures |
| 〃 | Step2 | Put the page images in the Markdown |
| 〃 | Step3 | Read with the VLM (a model that reads images), its use, the connection, the prompts, the page range |

For one file, a **page range** (like `3-5,8`) limits the pages that Step3 reads.

#### The output of a folder, and a file for each sheet

- **Output of a folder** (`--folder-layout`): what happens when a folder is added.
  - "Make the folder" (the default): a folder of its name is made in the output folder.
  - "Contents only": its files and sub-folders go straight into the output folder.
  - Names that clash are numbered, like `name (2)`. Files added one by one always go straight into the output folder.
- **A file for each sheet** (`--excel-per-sheet on`): one `<sheet>.md` for each sheet, and no `<book>.md`.
  - The page images and pictures are shared; the page numbers run through the whole book.
  - The separate VLM file and the chunks for RAG are split by sheet too.
  - Not for an xlsx that an external command converts.

```text
out/report/              # with "A file for each sheet"
├── Sales.md
├── Costs.md
└── images/              # page-001.png (Sales), page-002.png (Costs) ...
```

#### The file list

- The colour of the **State** mark: green done, orange some pages failed, red failed, accent colour running, grey waiting or interrupted.
- While Step3 reads a file, a bar in its Step3 column shows how far it is.
- **VLM usage** is the total of the tokens; point at it for the parts.
- Drag the bar between the file list and the page list to change their heights.

### Reading with the VLM (Step3)

Step3 adds what a VLM reads in the images to the text that Step1 took from the document.

| Where | Item | What it does |
|---|---|---|
| Row of Step3 | Read the page images with the VLM | Turns Step3 on or off |
| 〃 | Use of the VLM | **Add to the text** (the default) or **Read every page** |
| 〃 | Connection | The VLM connection. Set them up with the gear button |
| 〃 | Prompt | The prompt for each kind of file. Edit them with the pencil button |
| Details of the steps | Write the results to a separate file (name_vlm.md) | The VLM results go to `name_vlm.md`, not into `name.md` |
| 〃 | Tables | What is done with the tables of a page read whole (see "Tables" below) |
| 〃 | Leave out repeated tables | A table that the VLM wrote twice or more is kept once |

The VLM is sent the images and the text of Step1. With a connection to a service outside your network, they leave the network.

#### Add to the text, or read every page

| Use | What it does | When to use it |
|---|---|---|
| Add to the text (default) | The text and tables of Step1 stay. The VLM reads only the figures and adds what they show | Office documents. When the text must stay exact, or to save time and cost |
| Read every page | The VLM reads every page and writes it out | Documents that Step1 cannot extract well |

**Add to the text** is recommended. When a VLM writes out a whole page, it can misread characters that Step1 had right. A figure is sent on its own and large, so the values of a chart are read more exactly.

#### How "Add to the text" reads a page

| The page | How it is read | "VLM" column of the page list |
|---|---|---|
| Has figures that Step1 saved (pictures, shapes) | Each figure is sent with the text around it | Done (figures) |
| Has Word shapes that are not cut out | The page image is sent, and only the shapes are read | Done (figures) |
| Has no figure | Not sent | Not sent (the text is enough) |
| Has only the rest of the page before (a table row pushed over the break, and so on) | Not sent | Not sent (the text is enough) |
| Has almost no text (fewer than 20 characters) | The whole page is written out | Done |
| Has a picture that could not be saved | The whole page is written out | Done |
| A PDF, or a document of an external command | The whole page is written out | Done |

**When a figure fails.** The other figures of the page are still read and kept, and the page is shown as failed with the name of the figure (for example `pictures/page-003-2.png`). Retrying the failed pages (**Resume**, or **Mark pages that could not be read** in the preview and read them again; `--resume --retry-failed`) sends only the figures that failed. The others are not sent again, and their usage and cost are counted once. A figure is read again when its image, the text around it, the prompt, the model or the use of the VLM changed, and when you mark the page to be read again after it was done. If the login or a limit stops the run, the figures that were read stay and the rest is read at the next run.

With either use, these pages are never sent: deleted pages (an X over the page), blank pages, pages outside the page range, and pages with only the rest of a table (joined table).

In **VLM usage**:

- "none (not sent)": the page or document was not sent.
- "unavailable": a page was sent, but the VLM did not tell its usage.

#### Where what was read in a figure is written

It is written as a quote right after the figure, or after its caption ("Figure 1 …") if the caption comes next. For Word shapes, it comes after the paragraph of the shapes.

```markdown
![chart](pictures/page-001-1.png)

Figure 1. Response time by month

<!-- vlm:figure picture=pictures/page-001-1.png -->
> **What the VLM read in the figure**
>
> - July: 196 ms
> - August: 183 ms
<!-- vlm:figure-end -->
```

- Nothing is written when the VLM answers that it has nothing to add (`NONE`).
- A page written out whole is between `<!-- vlm:begin page=N -->` and `<!-- vlm:end -->`.
- With **Write the results to a separate file**, `name_vlm.md` also has the text and figures of Step1, so it can be read alone.

#### Step1 settings for "Add to the text"

- **Turn on "Save the pictures of the document".** When it is off, the pictures are not saved as files and cannot be read as figures.
- **Cut out the shapes** cuts the shapes out of the page image, so they are read as figures. The charts of Word are cut out too (their values are written as a table, so the VLM does not read them).
  - PowerPoint and Excel: groups, and shapes of half an inch or more.
  - Word: shapes, groups, drawing canvases and shapes in table cells. A shape that cannot be found for sure in the PDF is not cut out; the pictures in it are written as they are. Shapes of the old kind (VML) are not cut out.
- **Group nearby shapes** cuts out nearby shapes and pictures as one picture.
  - Those within 24 points up and down (`input.shapeGroupGapPoints` in `settings.json`), or on the same row.
  - Pictures laid over each other, and frames or numbers over a picture, become one picture too.
  - By slide in PowerPoint, by page in Word, by sheet in Excel.
- **Charts as pictures** cuts out a chart of Word as a figure, before the table of its values. Off, only the table of its values is written. For RAG the values are enough, so it is off in For RAG. See [Charts](#charts).
- The instruction for figures is in the **Figures** tab of the prompt settings (one for every kind of file).

#### Tables and repeated tables

These two apply **only to a page read whole** (every page with **Read every page**, and the pages written out whole with **Add to the text**). On a page where only figures were read, the tables are those of Step1.

| Tables setting | Result for a page read whole |
|---|---|
| use the VLM result | The tables the VLM read. A table over several pages is read on its first page |
| use the extracted text | If Step1 has a table on this page, it replaces the VLM table |
| do not keep in the VLM result | If Step1 has a table on this page, the VLM table is left out with a note |

- When Step1 found no table on the page, the VLM tables stay whichever is chosen.
- **Leave out repeated tables** keeps only the first of the same table (two or more data rows) in the VLM result.

#### After changing the settings

After the use of the VLM, the connection (the model) or a prompt is changed, **More > Run Step 3 again** (next to the run button) reads again the pages read with the earlier settings. Step1 and Step2 are not done again.

### Checking the results

Expand **Review: N** above the page list in the main window or in the preview.
It lists the warnings and failures that the conversion recorded.
Choose **Page N** to open that page; following the conversion stops in the preview.
**Page N (deleted)** is a warning about a page that you deleted afterwards; it is kept.
Items labeled **Document / page unknown** do not guess a page number.
**No review items** means there are no recorded items, not that the content is accurate or has been reviewed.
Before the conversion has finished, the heading says that nothing has been checked yet.

Double-click a file to open the preview.

To start from a specific page:

1. Select the document in the file list. Its pages are listed below.
2. Double-click the row of the page (or right-click > **Preview**).
3. If a preview is already open, it moves to that page, and **Follow** is turned off.

The preview shows the page image, the extracted text and the VLM result, as you choose: side by side or stacked, as preview or source.

| Action | What it does |
|---|---|
| **Follow** | Shows the page read last |
| Ctrl + wheel | Zooms the page image |
| Ctrl + 0 | Zoom back to 100% |
| Left, Right | Change the page |
| Wheel | Scrolls; stops at the end of a page, then changes the page |
| Drag with the right button | Scrolls |
| ◀ ▶ (Ctrl+Left, Ctrl+Right) | The previous and next file |

The zoom and scroll position are kept when the page changes.

![The preview window](images/preview.png)

The **Output** column of the file list shows where each document went. The right-click menu opens the folder or the Markdown.

#### Reading pages again

1. In the page list of the preview, tick the pages to read again.
   - **Mark this page** and **Mark pages that could not be read** tick them too.
   - **Mark for running Step 3 again** in the right-click menu of the file list ticks every page.
   - Ticked pages show "Waiting to run again".
2. Choose **More > Run Step 3 again (N pages)**. The pages are read with the connection and prompts chosen now, and the results are replaced.
3. A page that fails again keeps its earlier result and its tick.

### Opening a past output

1. Open **File > Past history...**, choose a row and press **View output...**. For a folder not in the history, use **Find a folder...**.
2. Choose a document. When it has several results, choose one in the box below.
3. Press **Preview**, **Open in Explorer** or **Open**.

- **Open** loads the files and the output folder into the main window. It does not start a conversion.
- Ctrl+click and Shift+click select several documents (the newest result of each is used).
- Opening an output does not change its files.
- When moving an output, move `.markporto` with it. Without it, `conversion.json` is read: preview and **Open** work, resuming does not.

### Taking an output to another PC

**File > Export to take away…** (or `markporto-cli export --from <output> --to <folder>`) copies a finished output to a **new** folder or ZIP.

| Goes in | Does not go in |
|---|---|
| The Markdown, `_vlm.md` and `_chunks.jsonl` (each can be left out) | `.markporto` (the state to resume), logs, `conversion.json` |
| The pictures that the Markdown and the chunks refer to (`images/`, `pictures/`) | The original Office or PDF files, pictures that nothing refers to, any other file |
| `markporto-export.json`: a list of the files with their sizes and SHA-256, the conditions and the problems | Your settings, access keys, prompts |

- The output and its `.markporto` are only read. They are not changed.
- The destination must be new. If the name is taken, `name (2)` is used. The destination cannot be the output folder, inside it, or a folder that holds it.
- Check first: **Check what is copied** (or `--plan`) shows what goes in, how many files are left out, and the problems.
- A problem makes the export *incomplete*, and nothing is written unless you allow it (`--allow-incomplete`): a picture that is missing, a file reference by a full path, or outside the folder of the document, a document that is not finished, a line of the chunks that does not fit. Then `markporto-export.json` says `"complete": false` and lists the problems, and the exit code is 1.
- Links to web pages are not followed and not copied. A link to the original file stays as it is, and is not copied.
- The copy is made in a name of its own beside the destination, checked file by file, and then moved to the destination. A stop, a failure or a file that cannot be read leaves nothing behind.
- While a conversion into the folder is running, the export does not run.
- A folder from an older version (without `conversion.json`) can be exported; its files are found by their names.
- `markporto-export.json` is written from a list of allowed items. It has no path of this PC, no job ID, no error message and no connection. **The text of the documents is copied as it is. It is not anonymized**, and it may hold a path. The export tells you when it finds the path of this PC in the text.
- A copy cannot be resumed (it has no `.markporto`). Convert again from the originals.

### Resuming an interrupted conversion

1. Choose the result with **View output...** (or **Find a folder...**) in **Past history...**.
2. Press **Open**.
3. Press **Resume** in the main window.

Results with failures, and interrupted ones given up for a later conversion, can be chosen too.

### Going back to the earlier state

Choosing inputs (files or folders) brings back their earlier state.

| What comes back | How |
|---|---|
| File list | Each file shows the state of its last conversion in the output folder |
| Output folder | The one the input was converted into (when the current one has no record). Not switched after you choose one yourself |
| Conditions | Those of the newest conversion of the first input (the preset shows **Earlier conditions**). Saved when you change a condition or start |

- Adding inputs whose earlier output folder or conditions differ asks first.
- **File > Past history...** lists the remembered inputs and output folders.
  - **Go back to this** (or a double click) brings back that screen.
  - Forgetting an entry does not delete any results.

### Converting again

| State in the list | Meaning |
|---|---|
| Not converted | No record in this output folder yet |
| Done, Done (some pages failed), Failed | The result of the last conversion |
| Not finished | Interrupted, or ended halfway |
| Step2 not run, Step3 not run | That step was off then and is on now |
| Changed since the conversion | The file changed after its last conversion |
| Running elsewhere | Another window or the command line converts it (left alone) |

There is one run button; its name follows the list, with the number of files in brackets (for example "Resume (go on 2, add a step 1, new 3)").

| Button or menu | What it does |
|---|---|
| Start | When every file is "Not converted": converts them all |
| Resume | Goes on where unfinished, retries failures, runs a step that was off, converts new files |
| Convert updated files | Changed, new and unfinished files, into their earlier folders |
| More > Reconvert all | Converts everything again with the current conditions |
| More > Convert the selected files again from Step 1 | Only the selected files. **Replaces the Markdown and page images in the earlier folder** |

- For **Start** and **Reconvert all**, **If the folder exists** chooses **Make a new one** or **Overwrite**.
- Turning off a step that was on leaves its earlier results.

#### Adding Step3 to files converted up to Step2

1. Choose the inputs of then.
2. Turn Step3 on and choose a connection. The list shows **Step3 not run**.
3. Press **Resume**. Only Step3 runs, and the Markdown is written again.

A file that changed is converted again from Step1.

### Work sets

The inputs, output folder and conditions can be saved under a name and opened later (**File > Save work set…**, **Open work set**, **Manage work sets…**).

- Opening one replaces the current inputs, output folder and conditions.
- Only the name of the VLM connection is kept; choose again if it is gone.
- Inputs that are gone are left out.

### VLM connections and prompts

They are in the **Settings** menu.

- Each kind of file can have several named prompts. Examples for a small local model and a cloud LLM are included.
- Choose the prompt on the main screen or with `--prompt <name>`.
- `{pagetext}` in a prompt sends the text of the page from Step1 with the image.
- The **Figures** tab is the instruction for reading figures with **Add to the text** (`{pagetext}` is the text around the figure).

![VLM connection settings](images/connections.png)

### Checking the setup

Before the first conversion, see what the chosen conditions need on this PC: **Settings > Check setup…**, or `markporto-cli check-setup`.

- It looks at the engine (Microsoft Office or LibreOffice), the extractors chosen for the kinds you convert, and (with Step 3 on) the VLM connection.
- It only looks. It starts no program, connects to nothing, sends nothing, installs nothing and changes no setting. It never shows an access key, the value of an environment variable or a prompt.
- A line that is missing says what to do. The command exits with 3 when something is missing.
- To reach a server, use **Test** in the VLM connection settings (or `check-connection`). To run an extractor, use **Try** in its settings.
- `--engine office|libreoffice` and `--step3 on|off` try other conditions without changing `settings.json`.

#### Preparing an extractor

1. Install the tool by its own instructions (see the tool's own page; commands change with versions).
2. Settings > Extractor settings: add the command and its arguments (`{input}`, `{output}` or `{outdir}`).
3. Press **Try** on a file to run it once.
4. Choose it for the kind of file, then run **Check setup…** to see that it is found.

### Command line

```powershell
markporto-cli convert D:\docs\report.docx --out D:\out
markporto-cli convert D:\docs --out D:\out --types docx,xlsx --recurse
markporto-cli convert D:\docs --out D:\out --step3 on --settings settings.json   # read with a VLM
markporto-cli convert --resume --out D:\out                                      # continue an interrupted run
markporto-cli list-jobs --out D:\out
markporto-cli check-connection --settings settings.json
```

| Command | What it does |
|---|---|
| `convert <paths...>` | Converts files and folders |
| `list-jobs --out <folder>` | Lists the jobs in an output folder (for `--resume --job`) |
| `check-connection [--connection <name>] [--image]` | Checks that the VLM connection answers and has the model (`--image`: that it reads an image) |
| `list-connections` | Lists the VLM connections (no access key is shown) |
| `check-setup [--engine <office\|libreoffice>] [--step3 <on\|off>]` | Looks at what the conditions need on this PC (nothing is run or sent; exit 3 when something is missing) |
| `export --from <output> --to <folder> [--zip] [--no-chunks] [--no-vlm] [--allow-incomplete] [--plan]` | Copies a finished output to a new folder or ZIP to take away (see above) |
| `consent <name> [--revoke]` | Agrees that a connection or extractor sends documents outside (`--revoke` withdraws it) |

- `--settings <file>` works with every command (the default is `%APPDATA%\MarkPortO\settings.json`).
- The options of `convert` win over `settings.json`.

**Where and what**

| Option | What it does |
|---|---|
| `--out <folder>` | The output folder |
| `--types docx,xlsx,pptx,pdf` | The kinds of file to convert in a folder |
| `--recurse` / `--no-recurse` | Include sub-folders, or not |
| `--changed-only` | Only changed, new and unfinished files, into their earlier folders |
| `--same-folder on\|off` | on: files converted before go into their earlier folders. off: a new folder each time |
| `--pages <range>` | For one file: the pages Step3 reads (`3-5,8`, `8-`, `--pages=-4`) |

**Step1 (reading the document)**

| Option | What it does |
|---|---|
| `--engine office\|libreoffice` | The engine that prints the page images |
| `--dpi <72-600>` | The resolution of the page images |
| `--folder-layout folder\|contents` | The output of a folder: make the folder (default) / contents only. Not with `--resume` |
| `--excel-per-sheet on\|off` | One Markdown for each Excel sheet (default off) |
| `--excel-range columns\|sheet\|print-area` | How an Excel sheet is cut into pages: all columns on a page / the whole sheet on a page / its print area |
| `--include-hidden` / `--no-include-hidden` | Include hidden sheets and slides, or not (one only: `--include-hidden-sheets`, `--include-hidden-slides`) |
| `--include-off-slide` / `--no-include-off-slide` | Write the text of shapes outside a slide (default), or not |
| `--emphasis` / `--no-emphasis` | Write bold and italic as `**` and `*` (default), or not |
| `--pdf-text on\|off` | Use the text of a PDF as the text of its pages (default on) |
| `--pictures on\|off` | Save the pictures of the document in `pictures/`. On for reading figures with **Add to the text** |
| `--shapes on\|off` | Cut the shapes out of the page image (default off) |
| `--group-shapes on\|off` | With `--shapes on`: cut out nearby shapes and pictures as one picture (default on) |
| `--chart-pictures on\|off` | With `--shapes on`: cut out a chart of Word as a figure; off writes only its values (default on, off with `--preset rag`) |
| `--extractor-docx\|xlsx\|pptx\|pdf <name>` | The extractor for that kind (`builtin` is the built-in one) |

**Step2 and Step3**

| Option | What it does |
|---|---|
| `--step2 on\|off` | Make the page images and write them in the Markdown |
| `--page-image image\|reference\|link` | How the page image is written (table below) |
| `--preset human\|rag\|<name>` | Use a preset |
| `--structure-note on\|off` | Write "About this Markdown" at the top (default on) |
| `--chunks on\|off` | Write the chunks for RAG (default off; on with `rag`) |
| `--chunk-tokens off\|64..8192` | With the chunks: cut them so that the text to embed is at most this many **estimated** tokens (default off: as before). Also with `--resume` |
| `--math text\|latex` | How the equations of Word and PowerPoint are written: a line of text (default) / LaTeX between `$`. Also with `--resume` |
| `--table-style notepm\|pipe\|html` | How tables are written: notePM `<` `^` for merged cells (default) / plain pipe table / HTML table. Also with `--resume` |
| `--step3 on\|off` | Read with the VLM |
| `--step3-mode supplement\|transcribe` | Add to the text (default) / read every page |
| `--connection <name>` | The VLM connection |
| `--prompt <name>` | The prompt for every kind (not with `--resume`) |
| `--prompt-docx\|xlsx\|pptx\|pdf <name>` | The prompt for one kind |
| `--vlm-separate on\|off` | Write the Step3 results to `name_vlm.md` |
| `--step1-tables off\|replace\|omit` | **Tables**: keep the VLM tables / replace them with the Step1 tables / leave them out |
| `--drop-repeated-tables on\|off` | Leave out repeated tables |
| `--max-pages <number>` | Stop after Step3 has read this many pages |
| `--max-cost <US dollars>` | Stop when the cost of Step3 reaches this (when the command tells it) |
| `--parallel <number>` | How many external commands run at once |

| `--page-image` | What is written in the Markdown |
|---|---|
| `reference` (default) | A comment `<!-- page-image: images/page-001.png -->`: hidden in a viewer, read by programs and models |
| `image` | `![Page 1](images/page-001.png)`: a viewer shows the image |
| `link` | `[Page 1](images/page-001.png)`: a viewer shows a link |

**Running and the result**

| Option | What it does |
|---|---|
| `--resume` | Continue an interrupted run (with `--out`) |
| `--job <id>` | The job to continue (see `list-jobs`) |
| `--retry-failed` | Convert the failed files again |
| `--result <file>` | Write the result as JSON |
| `--quiet` | Show less progress |

| Exit code | Meaning |
|---|---|
| `0` | Success |
| `1` | Some files failed |
| `2` | Invalid arguments or settings |
| `3` | The checks before the run failed (including a missing consent) |
| `4` | Stopped by a usage limit, a login, or a limit of pages or cost (use `--resume`) |
| `130` | Interrupted |

### `settings.json`

```json
{
  "schemaVersion": 1,
  "input": { "paths": ["D:\\docs"], "recurse": true, "types": ["docx", "xlsx", "pptx", "pdf"], "includeHiddenSheets": false, "includeHiddenSlides": false, "includeOffSlideText": true },
  "output": { "folder": "D:\\out" },
  "ui": { "language": "system", "theme": "system" },
  "engine": { "kind": "office" },
  "images": { "dpi": 150 },
  "steps": { "step2": true, "step3": true, "step3Mode": "supplement" },
  "vlm": {
    "selected": "local",
    "connections": [
      { "name": "local", "baseUrl": "http://localhost:1234/v1", "model": "vision-model", "apiKeyEnv": "MARKPORTO_API_KEY", "timeoutSeconds": 120 }
    ]
  }
}
```

- The location can be changed with the environment variable `MARKPORTO_SETTINGS`.
- `input.shapeGroupGapPoints`: the gap up and down for **Group nearby shapes** (points, default 24, 0 to 720). Not on the screen.
- Write the *name* of an environment variable (`apiKeyEnv`), not a key.
- A key typed in the app is stored so that only the current Windows user can read it (DPAPI), and never appears in logs or output.

### An external command writes the Markdown

A tool such as MarkItDown can write the Markdown. Install the tool yourself.

#### PDF files

The built-in extraction only takes the text of a PDF (headings run into the text, tables become plain words). For PDF files, an external tool is recommended.

| Tool | Notes |
|---|---|
| MarkItDown | Fast; keeps headings, lists and line breaks well |
| Docling | Makes the best tables; reads scanned PDFs; takes longer |
| Pandoc | Cannot read PDF (reads docx and pptx) |

#### Registering a command

1. Open **Settings > Extractor settings**.
2. Enter a name, the command and its arguments (**Template…** adds an example).
3. Press **Try…** to convert one document and check it.
4. Choose the command for each kind in the **Extractor** row.

On the command line: `--extractor-docx|xlsx|pptx|pdf <name>` (`builtin` for the built-in one).

```json
"extractors": [
  { "name": "markitdown", "command": "markitdown", "args": ["{input}", "-o", "{output}"] },
  { "name": "docling", "command": "docling", "args": ["{input}", "--to", "md", "--image-export-mode", "placeholder", "--output", "{outdir}"], "timeoutSeconds": 600 }
],
"input": { "extractors": { "pdf": "docling" } }
```

| Value | Meaning |
|---|---|
| `{input}` | The input file |
| `{output}` | The Markdown file to write |
| `{outdir}` | A folder for the command (the `.md` written there is read) |
| `{pages}` | The page file in that folder (only with `"pagesFile"`) |

- `"output": "stdout"` reads the standard output.
- The command is found in the `PATH` (or give the full path). No shell is used.
- Arguments differ between versions of a tool: try the command by hand first.

Installing (checked against each tool's own page on 2026-12-06; the tools change, so read their pages again before you install):

| Tool | Needs | Install | Command line |
|---|---|---|---|
| MarkItDown | Python 3.10 to 3.14 | `pip install 'markitdown[all]'` (in a virtual environment, as its page advises) | `markitdown <file> -o <out.md>` |
| Docling | Python 3.10 or later | `pip install docling` | `docling <file> --to md --output <folder>` (`--image-export-mode placeholder` leaves the pictures out; the default embeds them as text) |
| Pandoc | none | `winget install --source winget --exact --id JohnMacFarlane.Pandoc` (see its install page for other ways) | `pandoc <file> -t gfm -o <out.md>` |

- MarkPortO installs none of them and does not change your settings. Install a tool yourself, then **Try…** it, then run **Check setup…** to see that it is found.
- Docling uses models that are downloaded to a folder of its own (see its command-line page), so the first run can be slow.
- A tool installed in a virtual environment is found only if its program is in the `PATH`, or if you give the full path of its program.

#### How it differs from the built-in extraction

| Step | With an external command |
|---|---|
| Step1 | The page images are made; the command writes the text |
| Step2 | No page images in the Markdown of the command |
| Step3 | The page images are read, and the results go to `name_vlm.md` |

- The Markdown is what the command wrote. **It has no page marks and no page image references.**
- The chunks (`name_chunks.jsonl`) have no pages, unless the command also writes a page file (see below).
- When the command gives no text (a scanned PDF, for example), the VLM reads the pages if Step3 is on; otherwise the file fails.
- The built-in features and options (joined tables, bold, hidden sheets, and so on) do not apply.

#### Pages in the chunks (optional)

A command that knows which page each part of its Markdown came from can write that to a **page file**. MarkPortO then gives the chunks their `pages` and `pageImages`. It never guesses a page from the text.

1. Set `"pagesFile": "pages.json"` (the **Page file** field of the settings) and put `{pages}` (or `{outdir}`) in the arguments. The command writes the file in its output folder.
2. The file is JSON of version 1: the SHA-256 of the Markdown, and the parts of it, each with the page.

```json
{
  "version": 1,
  "markdownSha256": "<SHA-256 of the Markdown file, in UTF-8, as 64 hex digits>",
  "spans": [
    { "start": 0, "end": 120, "page": 1 },
    { "start": 120, "end": 340, "firstPage": 2, "lastPage": 3 }
  ]
}
```

- `start` and `end` count Unicode characters (code points) from the beginning of the Markdown that the command wrote. `end` is not in the part. The parts are in order and do not overlap. A page is a number from 1 to the pages of the document, the same as the page images.
- All of the file is used, or none of it. If it is missing, not JSON, of another version, for another text (the hash differs) or has a wrong part, the Markdown is kept, the chunks have no pages, and a warning says why (`ExtractorPagesMissing`, `ExtractorPagesInvalid`). The file may be 8 MiB at most, and is read from the output folder of the command only.
- A chunk has the first to the last page of the parts it is made of. Text in no part has no page, and is not put in a chunk with text that has one.
- If you change the `.md` after the conversion, its pages are no longer used when the chunks are written again (the warning `ExtractorPagesStale`).
- A command without this setting works as before. `conversion.json` has `conditions.extractorPages` (`used`, `missing` or `rejected`) only when a page file was asked for.
- "Try…" in the settings shows whether the page file was written and usable (its form only; the pages are checked against the document when it is converted).
- No command that writes this file is known to be available yet; it is for a command or a small script of your own.

#### Sending documents outside

Set `"sendsExternally": true` and agree to it (**Agree...** in the settings, or `markporto-cli consent <name>`).

### Reading with `claude`, `codex` or `opencode`

```json
{ "name": "cloud", "kind": "command", "command": "claude", "model": "haiku", "effort": "low", "parallel": 2, "maxPages": 200, "maxCostUsd": 3.0 }
```

- The command runs once for each image, in an empty temporary folder, without your own settings, hooks, memory or tools.
- It stops (and can be resumed) at a limit of pages or cost, a usage limit, a missing login, or three failures in a row.
- **The images and text are sent outside your network, and charges may apply.** Do not use it for confidential documents.
- Such a connection (and an OpenAI-compatible one outside the local network) is used only after you agree (**Agree...** or `markporto-cli consent <name>`).

## Output

```text
out/report/
├── report.md           # the Markdown (starts with the source name and a description)
├── report_vlm.md       # with --vlm-separate on: the Step3 results
├── report_chunks.jsonl # with the chunks for RAG
├── report.log          # each page, warnings, failures
├── conversion.json     # the record of the conversion (below)
├── images/             # the page images (Step2)
│   └── page-001.png
└── pictures/           # the pictures of the document and the cut-out shapes
    └── page-001-1.png
```

- A `<!-- page: N -->` line starts each page.
- Merged cells are written in the notePM style by default (`<` joins the cell on the left, `^` the cell above). **Tables** (`--table-style`) changes this:
  - `notepm`: as above.
  - `pipe`: a plain Markdown table. There is no mark; each cell that a merged cell covers has the value of the merged cell. An empty cell stays empty.
  - `html`: an HTML table; a merged cell is one cell with `rowspan` and `colspan`. Where the file had already lost the shape of a merge, no cell is merged and the cells stay empty.
  - Only the tables that MarkPortO reads from the file change. The Markdown of an extractor, the text of the VLM, and `<` or `^` that really are in a cell do not. The chunks for RAG never have an HTML table (a plain pipe table, or notePM when that is chosen).
  - In the HTML style the preview shows the tables as tables; other HTML in a Markdown file is still shown as text.
  - A merge cannot go over a page break: the part of a table on the next page starts with the value of its header row.
- Strikethrough text is written as `~~text~~`.
- **Equations** of Word and PowerPoint are written as a line of text by default (`a/b`, `x^2`). **Equations** (`--math latex`) writes them as LaTeX:
  - Between `$` in a line, or between `$$` when the equation is alone in its paragraph (a display equation in Word).
  - Kept: fractions, subscripts and superscripts (also together and nested), roots, sums and integrals with limits, delimiters (`\left` `\right`), matrices, accents, bars, functions such as `\sin` and `\lim`, and equation arrays.
  - A character that LaTeX reads as something else is escaped (`\%`, `\_`, `\{`, `\$`), and Japanese text is `\text{…}`. A `$` in the text around the equation is written `\$`, so that it is not read as an equation.
  - An equation that cannot be written without losing its structure stays a line of text in the same place, and a warning gives the number of them. No equation is dropped, and no character is replaced to make a guess.
  - Not changed: equations that are pictures, Excel, the VLM and the Markdown of an extractor. The text used to find the page of a paragraph is the same as before.
  - A document that was converted by an earlier version has no LaTeX to write: with `--resume --math latex` it stays text and a warning says so. Convert it again.
  - In an HTML table, a plain pipe table and the cells of any table the LaTeX is written as it is: its backslashes are not read as the escapes of Markdown. A `$` of the text stays `\$` there too (a viewer without math shows the backslash in an HTML cell).
  - Where two pieces meet (a symbol and the letter after it) a space ends the command, so that `\alpha` and `x` do not become `\alphax`. A `^` of the text is written `\hat{}`.
  - The chunks for RAG have the same style. The preview shows the LaTeX as it is written; it does not typeset it (it needs no network for that). `$` and `$$` are what Markdown viewers with math support (Obsidian and others) typeset.
- **Deleted pages**: a page that a drawn "×" covers nearly whole (70% each way, 60% in Word) is written only as `> **[Deleted page]**`.
  - The "×" is one multiply shape, or two crossing diagonal lines.
  - A "×" of text, a small one or a freehand one is not taken.

### Charts

A chart of Word, Excel or PowerPoint is written as a heading and a table of its values. With **Charts as pictures** (Word), the chart cut out of the page image comes before them.

```markdown
![](pictures/page-003-1.png)

#### Chart: Sales by year (bar)

|  | Tokyo | Osaka |
| --- | --- | --- |
| 2024 | 120 | 80 |
| 2025 | 150 | 95 |
```

- The heading has the title and the kind of the chart (`bar`, `line`, `pie` and so on; `bar+line` for a combined chart). A chart without a title is `(untitled)`; a chart of one series with an automatic title has the name of the series.
- The rows are the categories, the columns the series. The values are those saved in the file (as the chart was last drawn), with their number format.
- Where it is written:
  - Word: after the paragraph of the chart. A chart in a table cell comes after the table.
  - Excel: after the cells of the sheet.
  - PowerPoint: after the text of the slide, before the speaker notes.
- The picture of a Word chart is cut out when **Cut out the shapes** and **Charts as pictures** are on and the chart is found in the PDF. A chart smaller than half an inch is not cut out.
- The VLM (Step3) does not read a chart whose values are written: the values in the table are exact.

### The record of the conversion (`conversion.json`)

Each document folder tells what was converted, with which conditions, and how far it got.

- It holds: the source file (path, size, time), the output folder, the conditions (engine, DPI, Step1 to Step3, preset ...), the state, the number of pages, and the files written.
- It is written when a conversion starts, when each step ends, and when it ends or is interrupted.
- It has no API key, no path of an external command and no text of a prompt.
- A resume uses `.markporto`; `conversion.json` is a copy.
- To give the output to someone, use [Taking an output to another PC](#taking-an-output-to-another-pc): it writes `markporto-export.json` instead.
- **Giving the output to someone gives them the path of the source files (your folder names) too.**

```json
{
  "schemaVersion": 1,
  "source": { "path": "D:\\Designs\\v1.2\\design.docx", "relativePath": "v1.2/design.docx", "kind": "docx" },
  "status": "completed",
  "steps": { "step1": "done", "step2": "done", "step3": "notApplicable" },
  "conditions": { "preset": "rag", "engine": "office", "dpi": 150, "step3": false }
}
```

(An excerpt.)

### Chunks for RAG (`_chunks.jsonl`)

With "Write the chunks for RAG (_chunks.jsonl)" on (on in For RAG; `--chunks on`), `<name>_chunks.jsonl` is written next to the Markdown: the document cut into chunks for search (RAG). It is written again each time the Markdown is.

- One JSON object on each line (JSON Lines, UTF-8 without BOM, LF).
- A chunk starts at each heading; paragraphs are joined up to 1,500 characters.
- Tables and code are not cut in the middle (a long table is cut between rows, each part starting with the header row).
- What the VLM read in a figure is in the chunk of the figure.
- "About this Markdown", the table of contents, deleted pages and page comments are left out.

| Item | Content |
|---|---|
| `schemaVersion` | The version of the format (`1` now) |
| `id`, `prev`, `next` | The ID of the chunk (from `c0001`) and of the chunks before and after |
| `source`, `sourceModified` | The source file name and when it was last changed (UTC) |
| `path` | The path in the folder that was converted (for example `v1.2/basic design/design.docx`) |
| `markdown` | The Markdown file in the same folder |
| `headings` | The headings above the chunk (for example `["2. Data model", "2. Jobs and resuming"]`) |
| `kind` | `text`, `table`, `code`, `slide` or `page` |
| `pages`, `pageImages` | The pages (for example `[6, 7]`) and their images; `null` and empty for an external command |
| `sheet` | The sheet (xlsx only) |
| `text` | The text (Markdown) |

Give the source of an answer from `source` and `pages`, not from the model (a small model can write pages that do not exist).

#### Limit of the text to embed (optional)

An embedding model reads only so much at once. With **Chunk limit (tokens)** (`--chunk-tokens 512`, `output.chunkTokenBudget`; default none) the chunks are cut so that the text to embed is within the limit. Without it the file is exactly as before.

| Item | Content |
|---|---|
| `searchText` | The text to embed: the headings (`A > B`), a line break and `text`. `text` is not changed, so the display and the sources stay as they were |
| `tokenEstimate`, `tokenEstimator`, `tokenBudget` | The estimate for `searchText`, the name of the method (`markporto-heuristic-v1`) and the limit |
| `part` | `[2, 5]`: the second of 5 parts of one long paragraph, table row or code |

- **The tokens are an estimate.** MarkPortO gives each character a weight (English letters 0.3, Japanese 1.0, emoji 2.0 and so on). It is not the count of the tokenizer of any model, and no count is right for every model. Choose a limit with room under the limit of your model (for example 512 for a model that reads 512 tokens). MarkPortO does not read a model or send anything to count.
- The headings count too. If they are longer than half of the limit, `searchText` has only the nearest ones (`headings` keeps all of them).
- A paragraph is cut at lines, then sentences, then characters (not inside an emoji or a letter with its accent). A table is cut between rows, each part with the header row. Code is cut between lines, each part a closed block. Nothing is left out: the parts joined are the original.
- **What the limit covers:** only `searchText` (the headings and the text). The `markporto-rag` server adds the `passagePrefix` of its settings (for example `passage: `) before it, and a model adds its own special tokens, so the text that is really sent is longer than the estimate. Leave room for them. The server sends `searchText` whole and never cuts it.
- If the structure and the limit cannot both be kept, the chunk is cut or kept as it is, nothing is left out, and the warning `ChunksBudgetCompromised` says why: a row of a table or a line of code longer than the limit is cut inside (`row`, `line`); the opening line of a code block (its info string) is too long to repeat, so the block is cut as plain text (`fence`); the header row of a table is too long to repeat (`tableHeader`); the headings are shortened in `searchText` (`heading`); one text element (a letter with hundreds of combining marks, say) is longer than the limit alone and is kept whole, so its chunk is over the limit (`element`). In those cases `tokenEstimate` is above `tokenBudget`. The limit is kept in every other case.
- `pages`, `pageImages`, `sheet` and `headings` of the parts are those of the original. Unknown pages stay unknown.
- The `markporto-rag` server embeds `searchText` as it is. A file without it is embedded as before. When `searchText` changes, the vectors are made again.
- Whether the search gets better has not been measured.

```python
import json
chunks = [json.loads(line) for line in open("report/report_chunks.jsonl", encoding="utf-8")]
for c in chunks:
    if "resume" in c["text"]:
        pages = "-".join(map(str, sorted(set(c["pages"])))) if c["pages"] else "?"
        print(f'{c["source"]} p.{pages} / {" > ".join(c["headings"])}')
```

### Searching from Claude Code and similar tools

Register the MCP server `markporto-rag` (in `tools\markporto-rag\` of the ZIP) in a tool such as Claude Code, and its model searches the `_chunks.jsonl` files and answers with the source (file, pages, headings). No database is needed.

1. Convert with the chunks for RAG on.
2. Install [uv](https://docs.astral.sh/uv/) (`winget install astral-sh.uv`). Its first run fetches packages, so it needs the internet.
3. Make `%APPDATA%\MarkPortO\markporto-rag.json` (copy `markporto-rag.sample.json` and edit it). The smallest one has only the folders to search:

   ```json
   { "roots": ["D:\\MarkPortO-out"] }
   ```

4. Register it in the tool. For Claude Code (use the folder where you unpacked the ZIP):

   ```
   claude mcp add --scope user markporto-rag -- uv run --no-project --with mcp --with numpy python C:\MarkPortO\tools\markporto-rag\server.py
   ```

5. Ask, for example: "Find in the design documents how an interrupted conversion is resumed, with the pages."

- By default it connects to an embedding model of LM Studio (`http://localhost:1234/v1`) and also searches by meaning. Without it, it searches by keywords only.
- Other embedding models, cloud APIs, making the embeddings beforehand and other tools are in [tools/markporto-rag/README.md](../tools/markporto-rag/README.md).
- The documents do not leave the computer (only with a cloud API is the text of the chunks sent).
- A new conversion is read at the next search. Old output of the same document in the same folders is found twice.
- **Documents kept in a folder for each version** can be answered from an old version, or mixed. Search only the latest version (`roots`), or name the version when you ask ("in the design documents of v1.2, ...").
