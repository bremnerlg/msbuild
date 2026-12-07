// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
#if NET
using System.IO.Enumeration;
#endif
using System.Text;
using Microsoft.Build.Shared;

namespace Microsoft.Build.Framework
{
    /// <summary>
    /// dnvlf: Windows-style case-insensitive path resolution on case-sensitive filesystems.
    /// </summary>
    /// <remarks>
    /// Projects written on Windows name files with whatever case the author typed, because NTFS
    /// ignores case. On a case-sensitive filesystem those paths do not exist as written. These
    /// functions map such a path to the single on-disk entry it would have opened on Windows.
    /// </remarks>
    internal static partial class FileUtilities
    {
        /// <summary>
        /// Environment variable that turns the case fix off (value "1"), restoring plain case-sensitive behavior.
        /// </summary>
        internal const string CaseSensitivePathsEnvironmentVariable = "DNVLF_CASE_SENSITIVE_PATHS";

        /// <summary>
        /// True when the case fix runs: not on Windows (already case-insensitive) and not turned off.
        /// </summary>
        private static readonly bool s_fixPathCase =
            Path.DirectorySeparatorChar != WindowsDirectorySeparator
            && Environment.GetEnvironmentVariable(CaseSensitivePathsEnvironmentVariable) != "1";

        /// <summary>
        /// Listing value of a name that two or more entries of a directory share, differing only in case. Real entry
        /// names are never empty, so the empty string cannot be mistaken for one.
        /// </summary>
        private const string AmbiguousEntry = "";

        /// <summary>
        /// Directory listings by full directory path, each with the directory's last write time when it was listed.
        /// A listing maps a name, compared ignoring case, to the entry's on-disk name (or <see cref="AmbiguousEntry"/>).
        /// A listing is reused only while that time is unchanged: adding, removing or renaming an entry changes it,
        /// so files created by a build or between builds in a reused node are found.
        /// </summary>
        private static readonly ConcurrentDictionary<string, (DateTime LastWriteTimeUtc, Dictionary<string, string> Names)> s_directoryEntryNames = new(StringComparer.Ordinal);

        /// <summary>
        /// Same as <see cref="FixFilePathCase"/> for an MSBuild-escaped path, such as an item spec or an Import's Project.
        /// </summary>
        /// <param name="escapedPath">A file or directory path, MSBuild-escaped.</param>
        /// <param name="baseDirectory">Directory a relative <paramref name="escapedPath"/> is relative to; null means the current directory.</param>
        /// <returns>The path with on-disk case, escaped again; <paramref name="escapedPath"/> itself (the same instance) when nothing changed.</returns>
        internal static string FixEscapedFilePathCase(string escapedPath, string? baseDirectory)
        {
            string unescaped = EscapingUtilities.UnescapeAll(escapedPath);
            string fixedPath = FixFilePathCase(unescaped, baseDirectory);
            return ReferenceEquals(fixedPath, unescaped) ? escapedPath : EscapingUtilities.Escape(fixedPath);
        }

        /// <summary>
        /// Return <paramref name="path"/> with each component's case changed to match the disk, the way Windows
        /// would resolve it, or <paramref name="path"/> unchanged when no fix applies.
        /// </summary>
        /// <param name="path">A file or directory path, relative or rooted, with '\' or '/' separators. Not escaped.</param>
        /// <param name="baseDirectory">Directory a relative <paramref name="path"/> is relative to; null means the current directory.</param>
        /// <returns>
        /// The path with the original separators and relative/rooted form, components re-cased to the on-disk names.
        /// Unchanged when: the fix is off, the path is empty or contains wildcards, it exists as written,
        /// or some component has no case-insensitive match or more than one (ambiguous, e.g. Foo.cs and foo.cs).
        /// </returns>
        internal static string FixFilePathCase(string path, string? baseDirectory)
        {
            if (!s_fixPathCase || string.IsNullOrEmpty(path) || path.IndexOfAny(s_wildcardCharacters) >= 0)
            {
                return path;
            }

            string unixPath = FixFilePath(path);
            bool rooted = Path.IsPathRooted(unixPath);
            string start = rooted ? "/" : (baseDirectory ?? Directory.GetCurrentDirectory());
            string asWritten = rooted ? unixPath : Path.Combine(start, unixPath);
            if (FileOrDirectoryExistsNoThrow(asWritten))
            {
                return path;
            }

            // Split the original string into components and the separators between them, so the result keeps the
            // author's separators ('\' stays '\') and only the component text changes.
            var components = new List<string>();
            var separators = new List<string>();
            int componentStart = 0;
            for (int i = 0; i <= path.Length; i++)
            {
                if (i == path.Length || path[i] == UnixDirectorySeparator || path[i] == WindowsDirectorySeparator)
                {
                    components.Add(path.Substring(componentStart, i - componentStart));
                    separators.Add(i == path.Length ? string.Empty : path[i].ToString());
                    componentStart = i + 1;
                }
            }

            string current = start;
            bool changed = false;
            for (int i = 0; i < components.Count; i++)
            {
                string component = components[i];
                if (component.Length == 0 || component == ".")
                {
                    continue;
                }

                if (component == "..")
                {
                    current = Path.GetDirectoryName(current) ?? current;
                    continue;
                }

                string candidate = Path.Combine(current, component);
                if (FileOrDirectoryExistsNoThrow(candidate))
                {
                    current = candidate;
                    continue;
                }

                string? match = FindSingleCaseInsensitiveEntry(current, component);
                if (match is null)
                {
                    return path;
                }

                components[i] = match;
                current = Path.Combine(current, match);
                changed = true;
            }

            if (!changed)
            {
                return path;
            }

            var result = new StringBuilder(path.Length);
            for (int i = 0; i < components.Count; i++)
            {
                result.Append(components[i]).Append(separators[i]);
            }

            return result.ToString();
        }

        /// <summary>
        /// Find the one entry of <paramref name="directory"/> whose name equals <paramref name="name"/> ignoring case.
        /// </summary>
        /// <param name="directory">Full path of an existing directory.</param>
        /// <param name="name">Single path component to look up.</param>
        /// <returns>The on-disk entry name, or null when the directory can't be read or there is not exactly one match.</returns>
        private static string? FindSingleCaseInsensitiveEntry(string directory, string name)
        {
            DateTime lastWriteTimeUtc;
            try
            {
                lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(directory);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }

            if (!s_directoryEntryNames.TryGetValue(directory, out (DateTime LastWriteTimeUtc, Dictionary<string, string> Names) listing)
                || listing.LastWriteTimeUtc != lastWriteTimeUtc)
            {
                listing = (lastWriteTimeUtc, ListEntryNames(directory));
                s_directoryEntryNames[directory] = listing;
            }

            return listing.Names.TryGetValue(name, out string? entry) && entry.Length != 0 ? entry : null;
        }

        /// <summary>
        /// List the entries of a directory by name, without building their full paths.
        /// </summary>
        /// <param name="directory">Full directory path.</param>
        /// <returns>
        /// Entry names, compared ignoring case, each mapped to its on-disk name, or to <see cref="AmbiguousEntry"/> when
        /// two entries differ only in case; empty when the directory can't be read.
        /// </returns>
        private static Dictionary<string, string> ListEntryNames(string directory)
        {
            Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
            try
            {
#if NET
                FileSystemEnumerable<string> entries = new(
                    directory,
                    static (ref FileSystemEntry entry) => entry.FileName.ToString(),
                    new EnumerationOptions { AttributesToSkip = 0 });
#else
                IEnumerable<string> entries = Directory.EnumerateFileSystemEntries(directory);
#endif
                foreach (string entry in entries)
                {
                    string name = Path.GetFileName(entry);
                    names[name] = names.ContainsKey(name) ? AmbiguousEntry : name;
                }

                return names;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Characters that make an item spec a wildcard; globs list the disk and need no case fix.
        /// </summary>
        private static readonly char[] s_wildcardCharacters = ['*', '?'];
    }
}
