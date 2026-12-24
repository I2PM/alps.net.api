using System;
using System.IO;
using Alps.Api.Internal;

namespace Alps.Api
{
    /// <summary>
    /// Where a model is stored: the place <see cref="PassDocument.Open(IModelLocation, LoadOptions?)"/> reads it from
    /// and <see cref="PassDocument.Save()"/> writes it back to. A program that uses locations does not depend on the
    /// kind of storage; <see cref="ModelLocation.Of"/> chooses it from a text, for example from a configuration file.
    /// </summary>
    /// <remarks>
    /// The library brings files (<see cref="ModelLocation"/>) and models on a server (<see cref="HttpLocation"/>). Other
    /// storages, such as a database, are added by implementing this interface: reading and writing a whole model as
    /// bytes, with a revision that tells whether it has changed.
    /// </remarks>
    public interface IModelLocation
    {
        /// <summary>A name for messages, such as the file's path.</summary>
        string Name { get; }

        /// <summary>The format <see cref="Write"/> gets the model in.</summary>
        /// <exception cref="IOException">The format cannot be told, such as from a file name without a known extension.</exception>
        RdfFormat Format { get; }

        /// <summary>Reads the stored model.</summary>
        /// <exception cref="FileNotFoundException">There is none.</exception>
        StoredModel Read();

        /// <summary>Stores a model, replacing the stored one, and returns the new revision (never null or empty).</summary>
        /// <param name="content">The model in <see cref="Format"/>.</param>
        /// <param name="expectedRevision">The revision the stored model must still have; null to store in any case.</param>
        /// <exception cref="ConcurrentChangeException">
        /// The stored model has another revision or no longer exists; nothing is written.
        /// </exception>
        string Write(byte[] content, string? expectedRevision);
    }

    /// <summary>A stored model as read from an <see cref="IModelLocation"/>.</summary>
    public sealed class StoredModel
    {
        /// <summary>A stored model.</summary>
        /// <param name="content">The model's bytes.</param>
        /// <param name="format">Their format.</param>
        /// <param name="baseIri">Resolves relative IRIs in the content.</param>
        /// <param name="revision">Identifies this stored state: a different state has a different revision; never null or empty.</param>
        public StoredModel(byte[] content, RdfFormat format, string baseIri, string revision)
        {
            Content = content ?? throw new ArgumentNullException(nameof(content));
            Format = format;
            BaseIri = baseIri ?? throw new ArgumentNullException(nameof(baseIri));
            // without a revision, a save would overwrite the changes of others unnoticed
            Revision = string.IsNullOrEmpty(revision) ? throw new ArgumentException("A stored model needs a revision", nameof(revision)) : revision;
        }

        /// <summary>The model's bytes.</summary>
        public byte[] Content { get; }

        /// <summary>The format of <see cref="Content"/>.</summary>
        public RdfFormat Format { get; }

        /// <summary>Resolves relative IRIs in <see cref="Content"/>.</summary>
        public string BaseIri { get; }

        /// <summary>Identifies this stored state: a different state has a different revision. The text has no other meaning.</summary>
        public string Revision { get; }
    }

    /// <summary>The <see cref="IModelLocation"/> a text names, and files; for models on a server see <see cref="HttpLocation"/>.</summary>
    public static class ModelLocation
    {
        /// <summary>
        /// The location a text names: a file path, a <c>file:</c> URI, or the <c>http:</c> or <c>https:</c> address of a
        /// model on a server (an <see cref="HttpLocation"/>; see there for servers that want a login). A relative path is
        /// resolved against the current directory now, not when the file is read or written.
        /// </summary>
        /// <exception cref="ArgumentException">
        /// An address or <c>file:</c> URI is not valid, or an address contains a user name or password.
        /// </exception>
        public static IModelLocation Of(string location)
        {
            if (location == null) throw new ArgumentNullException(nameof(location));
            if (location.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
                || location.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) // also mistyped ones: they are no file names
            {
                return HttpLocation.At(location);
            }
            return File(location.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? PathOf(location) : location);
        }

        /// <summary>
        /// A file. It is written in the format of its extension, where <c>.ttl</c> means
        /// <see cref="RdfFormat.CanonicalTurtle"/>, the form made for git.
        /// </summary>
        public static IModelLocation File(string path) => new FileLocation(path, null);

        /// <summary>
        /// A file in the given format, whatever its extension: it is read and written in this format. (With RDF/XML or
        /// JSON-LD, the content decides between these two when it is read.)
        /// </summary>
        public static IModelLocation File(string path, RdfFormat format) => new FileLocation(path, format);

        private static string PathOf(string fileUri)
        {
            // Java writes file:/path; .NET reads that on Windows only, file:///path everywhere
            var rest = fileUri.Substring("file:".Length);
            var standard = rest.StartsWith("/", StringComparison.Ordinal) && !rest.StartsWith("//", StringComparison.Ordinal)
                ? "file://" + rest : fileUri;
            // a file has no query or fragment; in a path these characters are written %3F and %23
            if (fileUri.IndexOfAny(new[] { '?', '#' }) < 0 && Uri.TryCreate(standard, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                return uri.LocalPath;
            }
            throw new ArgumentException("Not a valid file: URI: " + fileUri, nameof(fileUri));
        }
    }

    /// <summary>
    /// The stored model was changed (or deleted) by someone else since the document was opened or last saved, so
    /// <see cref="PassDocument.Save()"/> wrote nothing. <see cref="PassDocument.MergeWithStored"/> combines both
    /// versions; <see cref="PassDocument.SaveAs"/> overwrites the stored one or saves elsewhere.
    /// </summary>
    public class ConcurrentChangeException : IOException
    {
        /// <summary>The exception for the location with this <see cref="IModelLocation.Name"/>.</summary>
        public ConcurrentChangeException(string locationName)
            : base("Not saved: " + locationName + " was changed by someone else since it was opened or last saved")
        {
        }
    }
}
