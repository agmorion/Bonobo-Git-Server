using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;

namespace Bonobo.Git.Server.Helpers
{
    /// <summary>
    /// What a repository-relative link in a markdown document points at.
    /// </summary>
    public enum MarkdownLinkTarget
    {
        /// <summary>A file, shown in the blob viewer.</summary>
        File,
        /// <summary>A folder, shown in the tree viewer.</summary>
        Directory,
        /// <summary>An image, served raw so it can be embedded.</summary>
        Image
    }

    /// <summary>
    /// Renders markdown (CommonMark plus GitHub/GitLab-style extensions) to sanitized HTML.
    /// </summary>
    public static class MarkdownRenderer
    {
        static readonly string[] MarkdownExtensions = { ".md", ".markdown", ".mdown", ".mkd", ".mkdn" };

        /// <summary>
        /// README file names in order of preference. Markdown variants first, then plain text.
        /// </summary>
        static readonly string[] ReadmeNames =
        {
            "readme.md", "readme.markdown", "readme.mdown", "readme.mkd", "readme.mkdn",
            "readme.txt", "readme"
        };

        static readonly Regex HasScheme = new Regex(@"^[a-zA-Z][a-zA-Z0-9+.\-]*:", RegexOptions.Compiled);

        // GitHub-style heading ids must be registered before UseAdvancedExtensions, which would
        // otherwise add the default AutoIdentifiers extension.
        static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
            .UseAdvancedExtensions()
            .Build();

        public static bool IsMarkdownFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            var extension = Path.GetExtension(path);
            return MarkdownExtensions.Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Picks the README to display from a folder's file names, or null if there is none.
        /// </summary>
        public static string FindReadme(IEnumerable<string> fileNames)
        {
            var names = fileNames.ToList();
            foreach (var candidate in ReadmeNames)
            {
                var match = names.FirstOrDefault(n => n.Equals(candidate, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    return match;
                }
            }
            return null;
        }

        /// <summary>
        /// Renders markdown to sanitized HTML.
        /// </summary>
        /// <param name="markdown">The markdown source.</param>
        /// <param name="baseDirectory">Repository path of the folder containing the document ("" for the root).
        /// Relative links are resolved against it.</param>
        /// <param name="urlForPath">Maps a repository path and link target to a URL. If null, relative links are left as they are.</param>
        public static string Render(string markdown, string baseDirectory, Func<string, MarkdownLinkTarget, string> urlForPath)
        {
            if (string.IsNullOrEmpty(markdown))
            {
                return string.Empty;
            }

            var html = Markdown.ToHtml(markdown, Pipeline);
            return CreateSanitizer(baseDirectory, urlForPath).Sanitize(html);
        }

        static HtmlSanitizer CreateSanitizer(string baseDirectory, Func<string, MarkdownLinkTarget, string> urlForPath)
        {
            var sanitizer = new HtmlSanitizer();
            sanitizer.AllowedAttributes.Add("id");
            sanitizer.AllowedAttributes.Add("class");
            sanitizer.AllowedSchemes.Add("mailto");

            if (urlForPath != null)
            {
                sanitizer.FilterUrl += (s, e) =>
                {
                    var rewritten = RewriteRelativeUrl(e.OriginalUrl, e.Tag, baseDirectory, urlForPath);
                    if (rewritten != null)
                    {
                        e.SanitizedUrl = rewritten;
                    }
                };
            }

            sanitizer.PostProcessDom += (s, e) =>
            {
                UnwrapDeadLinks(e.Document);
                AddHeadingAnchors(e.Document);
            };
            return sanitizer;
        }

        static string RewriteRelativeUrl(string url, IElement tag, string baseDirectory, Func<string, MarkdownLinkTarget, string> urlForPath)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }
            url = url.Trim();
            if (url.StartsWith("#") || url.StartsWith("//") || HasScheme.IsMatch(url))
            {
                return null;
            }

            string fragment = string.Empty;
            var hashIndex = url.IndexOf('#');
            if (hashIndex >= 0)
            {
                fragment = url.Substring(hashIndex);
                url = url.Substring(0, hashIndex);
            }
            var queryIndex = url.IndexOf('?');
            if (queryIndex >= 0)
            {
                url = url.Substring(0, queryIndex);
            }

            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(url);
            }
            catch (UriFormatException)
            {
                decoded = url;
            }

            var path = ResolveRepositoryPath(baseDirectory, decoded);
            bool isImage = tag != null && tag.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase);
            MarkdownLinkTarget target;
            if (isImage)
            {
                target = MarkdownLinkTarget.Image;
                fragment = string.Empty;
            }
            else if (path.Length == 0 || decoded.EndsWith("/"))
            {
                target = MarkdownLinkTarget.Directory;
            }
            else
            {
                target = MarkdownLinkTarget.File;
            }

            return urlForPath(path, target) + fragment;
        }

        /// <summary>
        /// Resolves a link relative to a folder in the repository. A leading "/" means the
        /// repository root. "." and ".." segments are applied; ".." never goes above the root.
        /// </summary>
        public static string ResolveRepositoryPath(string baseDirectory, string relativePath)
        {
            var segments = new List<string>();
            relativePath = (relativePath ?? string.Empty).Replace('\\', '/');
            if (!relativePath.StartsWith("/") && !string.IsNullOrEmpty(baseDirectory))
            {
                segments.AddRange(baseDirectory.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries));
            }

            foreach (var segment in relativePath.Split('/'))
            {
                if (segment.Length == 0 || segment == ".")
                {
                    continue;
                }
                if (segment == "..")
                {
                    if (segments.Count > 0)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }
                    continue;
                }
                segments.Add(segment);
            }
            return string.Join("/", segments);
        }

        /// <summary>
        /// Returns the folder part of a repository file path ("" for a file in the root).
        /// </summary>
        public static string DirectoryOf(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                return string.Empty;
            }
            var normalized = filePath.Replace('\\', '/');
            var slash = normalized.LastIndexOf('/');
            return slash < 0 ? string.Empty : normalized.Substring(0, slash);
        }

        /// <summary>
        /// Replaces links whose href was removed (e.g. javascript: URLs) with their text, so they
        /// don't look clickable.  Named anchors (id or name) are kept as link targets.
        /// </summary>
        static void UnwrapDeadLinks(IDocument document)
        {
            foreach (var link in document.QuerySelectorAll("a:not([href]):not([id]):not([name])").ToList())
            {
                while (link.FirstChild != null)
                {
                    link.Parent.InsertBefore(link.FirstChild, link);
                }
                link.Remove();
            }
        }

        static void AddHeadingAnchors(IDocument document)
        {
            foreach (var heading in document.QuerySelectorAll("h1[id], h2[id], h3[id], h4[id], h5[id], h6[id]"))
            {
                var anchor = document.CreateElement("a");
                anchor.SetAttribute("class", "anchor");
                anchor.SetAttribute("href", "#" + heading.Id);
                anchor.SetAttribute("aria-hidden", "true");
                anchor.TextContent = "#";
                heading.Prepend(anchor);
            }
        }
    }
}
