# Changelog

## 0.4.18 (2026-12-24)

### What's new

- If three pages in a row fail in the same way during Step 3, MarkPortO now moves on to the next file. This applies to both normal conversions and Step 3 reruns.
- Use **Resume** to retry failed pages and finish unread pages without repeating successful ones.

### Security

- Updated Mermaid to 11.17.2 to address several security issues in diagram previews, including [cross-site scripting in sequence diagrams](https://github.com/advisories/GHSA-7rqq-prvp-x9jh) and [a hang when rendering Gantt charts](https://github.com/advisories/GHSA-6m6c-36f7-fhxh).

## Earlier versions

For 0.4.17 and earlier, see [Releases](https://github.com/umineko73/MarkPortO/releases).
