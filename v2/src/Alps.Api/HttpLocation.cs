using System;
using System.IO;
using Alps.Api.Internal;

namespace Alps.Api
{
    /// <summary>
    /// A model on a server, read with HTTP GET and written with HTTP PUT: a named graph of a triple store that speaks the
    /// SPARQL 1.1 Graph Store Protocol, such as Apache Jena Fuseki or Oxigraph (see <see cref="Graph"/>), or any address
    /// at which a server offers a model file (saving needs a server that accepts PUT there).
    /// </summary>
    /// <remarks>
    /// <para><b>Changes of others.</b> The revision is the model's content hash (<see cref="PassDocument.ContentHash"/>),
    /// so it does not matter in which order or format the server sends the statements. Before writing, the location reads
    /// the stored model again and compares. If the server sends an <c>ETag</c>, the write is bound to exactly that state
    /// with <c>If-Match</c>; otherwise a change in the moment between checking and writing goes unnoticed. (Fuseki 6.4 and
    /// Oxigraph 0.5 send none.) After writing, it reads the model back, because some triple stores rewrite values, such
    /// as <c>"007"</c> to <c>"7"</c>: that does not count as a change by someone else.</para>
    /// <para><b>Credentials</b> are sent over HTTPS, and over plain HTTP only to this computer or after
    /// <see cref="AllowPlainHttp"/>. With credentials, redirects are not followed, so they never reach another
    /// address.</para>
    /// <para>Reading and writing block the calling thread, for at most 60 seconds per request; they may be used on a UI
    /// thread. Immutable: the methods that change something return a new location.</para>
    /// </remarks>
    public sealed class HttpLocation : IModelLocation
    {
        private readonly HttpAddress address;
        private readonly ModelCredentials? credentials;
        private readonly RdfFormat? format;
        private readonly bool plainHttpAllowed;

        private HttpLocation(HttpAddress address, ModelCredentials? credentials, RdfFormat? format, bool plainHttpAllowed)
        {
            this.address = address;
            this.credentials = credentials;
            this.format = format;
            this.plainHttpAllowed = plainHttpAllowed;
        }

        /// <summary>The model at an <c>http:</c> or <c>https:</c> address.</summary>
        /// <exception cref="ArgumentException">
        /// It is not a valid address, or contains a user name or password (use <see cref="WithCredentials"/> instead).
        /// </exception>
        public static HttpLocation At(string address) =>
            new HttpLocation(HttpAddress.Parse(address ?? throw new ArgumentNullException(nameof(address))), null, null, false);

        /// <summary>A named graph of a triple store.</summary>
        /// <param name="graphStore">
        /// The address of the store's Graph Store Protocol service, for example <c>https://server/dataset/data</c>
        /// (Fuseki) or <c>https://server/store</c> (Oxigraph).
        /// </param>
        /// <param name="graphIri">The graph's IRI; usually the model's.</param>
        /// <exception cref="ArgumentException">The store's address is not valid, or contains a user name or password.</exception>
        public static HttpLocation Graph(string graphStore, string graphIri)
        {
            if (graphIri == null) throw new ArgumentNullException(nameof(graphIri));
            var store = At(graphStore);
            return At(graphStore + (store.address.Query == null ? "?" : "&") + "graph=" + HttpAddress.EncodeParameter(graphIri));
        }

        /// <summary>This location with credentials.</summary>
        public HttpLocation WithCredentials(ModelCredentials credentials) =>
            new HttpLocation(address, credentials ?? throw new ArgumentNullException(nameof(credentials)), format, plainHttpAllowed);

        /// <summary>
        /// This location, writing the given format. Without it, an address that ends in a file name with a known extension
        /// is written in that format; everything else, such as a graph, in <see cref="RdfFormat.CanonicalTurtle"/>.
        /// </summary>
        public HttpLocation WithFormat(RdfFormat format) => new HttpLocation(address, credentials, format, plainHttpAllowed);

        /// <summary>This location, sending credentials over plain HTTP too. Anyone on the way can then read them.</summary>
        public HttpLocation AllowPlainHttp() => new HttpLocation(address, credentials, format, true);

        /// <summary>The address.</summary>
        public string Name => address.Text;

        /// <summary>The format the model is written in (see <see cref="WithFormat"/>).</summary>
        public RdfFormat Format => format ?? address.FormatToWrite;

        /// <summary>Reads the model from the server.</summary>
        /// <exception cref="FileNotFoundException">There is no model at the address.</exception>
        /// <exception cref="IOException">The server does not answer, refuses, or sends something else than a model.</exception>
        /// <exception cref="UnreadableDocumentException">The stored model is not a readable RDF document.</exception>
        public StoredModel Read() => HttpModels.Read(address, Authorization());

        /// <summary>Stores a model on the server, replacing the stored one, and returns the new revision.</summary>
        /// <param name="content">The model in <see cref="Format"/>.</param>
        /// <param name="expectedRevision">The revision the stored model must still have; null to store in any case.</param>
        /// <exception cref="ConcurrentChangeException">
        /// The stored model has another revision or no longer exists; nothing is written.
        /// </exception>
        /// <exception cref="IOException">The server does not answer, or refuses.</exception>
        public string Write(byte[] content, string? expectedRevision) => HttpModels.Write(address, Authorization(),
            content ?? throw new ArgumentNullException(nameof(content)), Format, expectedRevision);

        private string? Authorization()
        {
            if (credentials == null) return null;
            if (!address.IsHttps && !plainHttpAllowed && !address.IsThisComputer)
            {
                throw new IOException("Credentials are not sent over plain HTTP to " + address.Host
                    + ": use https, or AllowPlainHttp()");
            }
            var value = credentials.GetAuthorization();
            if (value == null) return null;
            // checked here because the messages of the HTTP classes would show the value
            foreach (var c in value)
            {
                if (c < ' ' || c > '~') throw new IOException("The credentials contain a character that cannot be sent, such as a line break");
            }
            return value;
        }

        /// <summary>The address.</summary>
        public override string ToString() => Name;
    }
}
