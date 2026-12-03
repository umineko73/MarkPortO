// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 umineko73
//
// This file is part of MarkPortO.
//
// MarkPortO is free software: you can redistribute it and/or modify it under the terms of
// the GNU General Public License, version 3 only, as published by the Free Software Foundation.
//
// MarkPortO is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
// without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with MarkPortO.
// If not, see <https://www.gnu.org/licenses/gpl-3.0.html>.

using MarkPortO.Core.Jobs.Models;
using MarkPortO.Core.Localization;
using MarkPortO.Core.Ooxml;

namespace MarkPortO.Core.Pipeline;

/// <summary>
/// The file that Step1 reads: the input itself, or a copy of it when another program has it open. Word and Excel keep the file open for
/// writing, and then it can only be read by a reader that allows that; the engines and the libraries do not. The copy has what was saved
/// last. Other inputs are not copied: a document can show its own path (a field) or refer to files beside it.
/// </summary>
internal static class SourceSnapshot
{
    private const int Attempts = 5;

    /// <summary>A longer path is not given to the Office programs.</summary>
    private const int MaxPathLength = 200;

    /// <param name="wait">How long to wait before the copy is made again, when the file was saved while it was copied.</param>
    /// <exception cref="InvalidDocumentException">The file is open in a program that lets no one read it.</exception>
    public static async Task<string> PrepareAsync(string source, DocumentKind kind, string workDirectory,
        CancellationToken cancellationToken, TimeSpan? wait = null)
    {
        // PowerPoint cannot open a presentation that the user has open in it, also when the file itself can be read.
        if (!File.Exists(source) || (kind != DocumentKind.Pptx && !IsOpenForWriting(source)))
        {
            return source;
        }

        var folder = Path.Combine(workDirectory, "source");
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, Path.GetFileName(source));
        if (copy.Length > MaxPathLength)
        {
            copy = Path.Combine(folder, "document" + Path.GetExtension(source));
        }

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var before = Stamp(source);
                File.Copy(source, copy, overwrite: true);
                File.SetAttributes(copy, FileAttributes.Normal);
                if (Stamp(source) == before)
                {
                    return copy;
                }

                if (attempt >= Attempts)
                {
                    throw new InvalidDocumentException(
                        Loc.T("The file is open in a program. Close it there, then convert it again."));
                }
            }
            catch (UnauthorizedAccessException)
            {
                return source; // the check of the document says what is wrong
            }
            catch (IOException ex) when (attempt >= Attempts && OoxmlPackage.IsSharingViolation(ex))
            {
                throw new InvalidDocumentException(
                    Loc.T("The file is open in a program. Close it there, then convert it again."), ex);
            }
            catch (IOException) when (attempt < Attempts)
            {
                // Being saved (Word puts a new file in the place of the old one): try again.
            }

            await Task.Delay(wait ?? TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What an extractor reads: the input itself, since it can use the files beside it, and what was prepared only when the input
    /// cannot be read (a presentation is always copied, also when no one has it open) or was saved since: the page images are of the
    /// copy.</summary>
    public static string ForExtractor(string source, string prepared)
    {
        try
        {
            return !IsOpenForWriting(source) && Stamp(source) == Stamp(prepared) ? source : prepared; // a copy has the time of its source
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return prepared;
        }
    }

    private static (long Length, DateTime Written) Stamp(string path)
    {
        var info = new FileInfo(path);
        return (info.Length, info.LastWriteTimeUtc);
    }

    private static bool IsOpenForWriting(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (IOException ex)
        {
            return OoxmlPackage.IsSharingViolation(ex);
        }
        catch (UnauthorizedAccessException)
        {
            return false; // the check of the document says what is wrong
        }
    }
}
