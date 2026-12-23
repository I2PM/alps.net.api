using System;
using System.IO;

namespace Alps.Api.Internal
{
    /// <summary>A model in a file; its revision is the SHA-256 of the file's bytes.</summary>
    internal sealed class FileLocation : IModelLocation
    {
        /// <summary>The absolute path, so that the location stays the same if the current directory changes.</summary>
        private readonly string fullPath;
        private readonly RdfFormat? chosenFormat;

        public FileLocation(string path, RdfFormat? chosenFormat)
        {
            Name = path ?? throw new ArgumentNullException(nameof(path));
            fullPath = Path.GetFullPath(path);
            this.chosenFormat = chosenFormat;
        }

        public string Name { get; }

        public RdfFormat Format
        {
            get
            {
                var format = chosenFormat ?? RdfFormats.FromFileName(fullPath)
                    ?? throw new IOException("Cannot tell the RDF format from the file name: " + Name);
                return chosenFormat == null && format == RdfFormat.Turtle ? RdfFormat.CanonicalTurtle : format;
            }
        }

        public StoredModel Read()
        {
            var content = ReadBytes();
            // A chosen format is the file's format, whatever its name; only RDF/XML and JSON-LD are told apart by content.
            var format = (chosenFormat == RdfFormat.CanonicalTurtle ? chosenFormat : null)
                ?? RdfParsers.DetectFormat(IriRepair.DecodeUtf8(content), chosenFormat ?? RdfFormats.FromFileName(fullPath))
                ?? throw new UnreadableDocumentException("Unknown RDF format: " + Name);
            return new StoredModel(content, format, new Uri(fullPath).AbsoluteUri, CanonicalTurtle.Sha256(content));
        }

        /// <summary>
        /// Compares and writes in two steps: a change by another program in the moment between them is not noticed.
        /// </summary>
        public string Write(byte[] content, string? expectedRevision)
        {
            if (expectedRevision != null)
            {
                string? current;
                try
                {
                    current = CanonicalTurtle.Sha256(ReadBytes());
                }
                catch (FileNotFoundException)
                {
                    current = null; // deleted
                }
                if (current != expectedRevision) throw new ConcurrentChangeException(Name);
            }
            File.WriteAllBytes(fullPath, content);
            return CanonicalTurtle.Sha256(content);
        }

        /// <summary>The file's bytes; a missing folder is a missing file.</summary>
        private byte[] ReadBytes()
        {
            try
            {
                return File.ReadAllBytes(fullPath);
            }
            catch (DirectoryNotFoundException e)
            {
                throw new FileNotFoundException("Could not find file '" + fullPath + "'.", fullPath, e);
            }
        }

        public override string ToString() => Name;
    }
}
