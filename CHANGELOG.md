# Changelog

## 0.4.19 (2026-12-29)

### What's new

- The file list is not reloaded each time a conversion option changes. Press F5 to refresh it.
- The search server answers at once from the index it has, and checks the output folders again in the background. The new `scanSeconds` setting (default 10) sets how often; 0 checks on every search.
- The search server does not start embedding documents while its configuration has an error.
- Step 2 or Step 3 can be added to finished files opened from past outputs.

### Fixes

- Page re-read marks are no longer lost after Step 2 is switched on following a conversion.
- Resuming an earlier run no longer goes on with a newer run of the same file.
- A filter that leaves no file no longer shows an earlier run after F5.
- A damaged job record with an empty input no longer stops the file list from updating.

## 0.4.18 (2026-12-24)

### What's new

- If three pages in a row fail in the same way during Step 3, MarkPortO now moves on to the next file. This applies to both normal conversions and Step 3 reruns.
- Use **Resume** to retry failed pages and finish unread pages without repeating successful ones.

### Security

- Updated Mermaid to 11.17.2 to address several security issues in diagram previews, including [cross-site scripting in sequence diagrams](https://github.com/advisories/GHSA-7rqq-prvp-x9jh) and [a hang when rendering Gantt charts](https://github.com/advisories/GHSA-6m6c-36f7-fhxh).

## Earlier versions

For 0.4.17 and earlier, see [Releases](https://github.com/umineko73/MarkPortO/releases).
