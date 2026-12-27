using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Alps.Api.Internal
{
    /// <summary>Reads and writes models over HTTP, for <see cref="HttpLocation"/>.</summary>
    internal static class HttpModels
    {
        private const string Accept = "text/turtle, application/n-triples;q=0.9, application/rdf+xml;q=0.8, "
            + "application/ld+json;q=0.7, */*;q=0.1";

        private const int MaxRedirects = 5;

        /// <summary>For a whole reading or writing request, from connecting to the last byte; shorter in tests.</summary>
        internal static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>
        /// The one client, made when first needed. It never follows redirects: <see cref="Get"/> does, because the client
        /// of .NET Framework would also go from https to http.
        /// </summary>
        private static readonly Lazy<HttpClient> Client = new Lazy<HttpClient>(() =>
            new HttpClient(NewHandler()) { Timeout = System.Threading.Timeout.InfiniteTimeSpan });

#if NET8_0_OR_GREATER
        private static HttpMessageHandler NewHandler() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5), // notices when a server moves to another IP address
            Proxy = new NoProxyForThisComputer(HttpClient.DefaultProxy),
        };

        /// <summary>The system's proxy, but none for this computer: logins sent there over plain HTTP must not leave it.</summary>
        private sealed class NoProxyForThisComputer : IWebProxy
        {
            private readonly IWebProxy system;

            public NoProxyForThisComputer(IWebProxy system) => this.system = system;

            public ICredentials? Credentials
            {
                get => system.Credentials;
                set => throw new NotSupportedException();
            }

            public Uri? GetProxy(Uri destination) => IsBypassed(destination) ? null : system.GetProxy(destination);

            public bool IsBypassed(Uri host) => HttpAddress.IsLocal(host.Host) || system.IsBypassed(host);
        }
#else
        private static HttpMessageHandler NewHandler()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseDefaultCredentials = false,
                Credentials = null,
                PreAuthenticate = false,
            };
            // .NET Framework starts with TLS 1.0 if the program was not made for 4.7 or later, as with some hosts of
            // add-ins. This sets the versions for this client only, not for the process (ServicePointManager). It has no
            // time limit for connecting; Windows gives up after about 21 seconds.
            if (RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal))
            {
                try
                {
                    handler.SslProtocols = SslProtocols.Tls12 | (SslProtocols)12288; // TLS 1.3
                }
                catch (Exception e) when (e is NotSupportedException || e is ArgumentException)
                {
                    handler.SslProtocols = SslProtocols.Tls12;
                }
            }
            return handler;
        }
#endif

        // ---------------------------------------------------------------- reading and writing

        /// <summary>A complete answer of a server.</summary>
        private sealed class Answer
        {
            public Answer(int status, string? contentType, string? etag, string? redirect, byte[] body)
            {
                Status = status;
                ContentType = contentType;
                ETag = etag;
                Redirect = redirect;
                Body = body;
            }

            public int Status { get; }

            public string? ContentType { get; }

            public string? ETag { get; }

            public string? Redirect { get; }

            public byte[] Body { get; }
        }

        public static StoredModel Read(HttpAddress address, string? authorization) => Get(address, authorization).Stored;

        public static string Write(HttpAddress address, string? authorization, byte[] content, RdfFormat format, string? expectedRevision)
        {
            var written = Revision(content, format, address.BaseIri); // first: nothing may fail once the model is stored
            string? etag = null;
            if (expectedRevision != null)
            {
                StoredModel current;
                try
                {
                    (current, etag) = Get(address, authorization);
                }
                catch (FileNotFoundException)
                {
                    throw new ConcurrentChangeException(address.Text); // deleted
                }
                catch (UnreadableDocumentException e)
                {
                    throw new IOException("Not saved: what is stored at " + address.Text + " now is not a readable model: " + e.Message, e);
                }
                if (current.Revision != expectedRevision) throw new ConcurrentChangeException(address.Text);
            }
            var answer = Send(address.Text, () =>
            {
                var request = NewRequest(HttpMethod.Put, address.Text, authorization);
                request.Content = new ByteArrayContent(content);
                request.Content.Headers.TryAddWithoutValidation("Content-Type", MediaType(format));
                if (etag != null) request.Headers.TryAddWithoutValidation("If-Match", etag);
                // .NET Framework would first ask whether it may send the model, which not every server understands
                request.Headers.ExpectContinue = false;
                return request;
            }, false);
            if (answer.Status == 412 && expectedRevision != null) throw new ConcurrentChangeException(address.Text);
            if (answer.Status / 100 != 2) throw Failure("save", address, authorization, answer);
            return RevisionAfterWriting(address, authorization, content, format, written);
        }

        /// <summary>
        /// Triple stores may rewrite values: Oxigraph and Fuseki's database turn <c>"007"</c> into <c>"7"</c>, Oxigraph
        /// also <c>"PT0H30M"</c> into <c>"PT30M"</c>. So the stored model is read back: if it differs from the written one
        /// in nothing but such values, its revision counts. With any other difference someone else was faster; the
        /// revision of the written model then makes the next save notice it.
        /// </summary>
        private static string RevisionAfterWriting(HttpAddress address, string? authorization, byte[] content, RdfFormat format, string written)
        {
            try
            {
                var now = Get(address, authorization).Stored;
                if (now.Revision == written) return written;
                var onlyValues = HashWithoutValues(now.Content, now.Format, now.BaseIri) == HashWithoutValues(content, format, address.BaseIri);
                return onlyValues ? now.Revision : written;
            }
            catch (Exception e) when (e is IOException || e is UnreadableDocumentException || e is InvalidOperationException)
            {
                return written; // the model is stored; that it cannot be read back must not look like a failed save
            }
        }

        private static (StoredModel Stored, string? ETag) Get(HttpAddress address, string? authorization)
        {
            // Redirects only without credentials, so that these never reach another address
            var answer = Send(address.Text, null, authorization == null, authorization);
            if (answer.Status == 404 || answer.Status == 410)
            {
                throw new FileNotFoundException("There is no model at " + address.Text, address.Text);
            }
            if (answer.Status != 200) throw Failure("read", address, authorization, answer);
            var format = FormatOf(answer, address) ?? throw new IOException("The server did not send a model from " + address.Text
                + " (content type " + (answer.ContentType ?? "missing") + ")");
            // Only a strong ETag identifies the exact state (RFC 9110, If-Match).
            var etag = answer.ETag != null && answer.ETag.StartsWith("\"", StringComparison.Ordinal) ? answer.ETag : null;
            return (new StoredModel(answer.Body, format, address.BaseIri, Revision(answer.Body, format, address.BaseIri)), etag);
        }

        /// <summary>
        /// The content hash; the hash of the bytes for a model that has none (see <see cref="PassDocument.ContentHash"/>),
        /// and for one that cannot be read with the default options: the caller's options may allow it, or else reading it
        /// reports why.
        /// </summary>
        private static string Revision(byte[] content, RdfFormat format, string baseIri)
        {
            try
            {
                return ParseQuietly(content, format, baseIri).ContentHash();
            }
            catch (Exception e) when (e is InvalidOperationException || e is UnreadableDocumentException)
            {
                return "bytes:" + CanonicalTurtle.Sha256(content);
            }
        }

        /// <summary>Reads for a comparison only: opening the model logs its load issues, once.</summary>
        private static PassDocument ParseQuietly(byte[] content, RdfFormat format, string baseIri) =>
            PassDocument.Parse(content, new ParseOptions { Format = format, BaseIri = baseIri, Quiet = true });

        /// <summary>
        /// A hash of a model's statements that ignores how values are written: every literal of an XSD type other than
        /// string counts as the same.
        /// </summary>
        private static string HashWithoutValues(byte[] content, RdfFormat format, string baseIri)
        {
            const string xsd = "http://www.w3.org/2001/XMLSchema#";
            var some = RdfTerm.Literal("", "urn:value");
            var raw = ParseQuietly(content, format, baseIri).RawGraph;
            var result = new PassGraph(raw.Triples.Select(t =>
                t.Object.Datatype.StartsWith(xsd, StringComparison.Ordinal) && t.Object.Datatype != RdfTerm.XsdString
                    ? new RdfTriple(t.Subject, t.Predicate, some) : t));
            return CanonicalTurtle.Sha256(CanonicalTurtle.Write(result, Array.Empty<string>()));
        }

        // ---------------------------------------------------------------- requests

        private static HttpRequestMessage NewRequest(HttpMethod method, string address, string? authorization)
        {
            var request = new HttpRequestMessage(method, HttpAddress.RequestUri(address));
            request.Headers.TryAddWithoutValidation("User-Agent", "alps.net.api"); // some servers refuse requests without one
            // A compressed answer can have another ETag than the model itself, which If-Match would then not find
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (authorization != null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
            return request;
        }

        private static HttpRequestMessage NewGet(string address, string? authorization)
        {
            var request = NewRequest(HttpMethod.Get, address, authorization);
            request.Headers.TryAddWithoutValidation("Accept", Accept);
            request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
            return request;
        }

        /// <summary>Sends a request (null: a GET) and waits for the whole answer.</summary>
        private static Answer Send(string address, Func<HttpRequestMessage>? newRequest, bool followRedirects, string? authorization = null)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            try
            {
                // On the thread pool, where no SynchronizationContext wants the continuations to run on the thread that
                // waits here: a UI thread would wait for itself.
                return Task.Run(async () =>
                {
                    var current = address;
                    for (var redirects = 0; ; redirects++)
                    {
                        using var request = newRequest?.Invoke() ?? NewGet(current, authorization);
                        var answer = await SendAsync(request, timeout.Token).ConfigureAwait(false);
                        if (!followRedirects || answer.Redirect == null || redirects == MaxRedirects) return answer;
                        var next = HttpAddress.Redirected(current, answer.Redirect);
                        if (next == null) return answer;
                        current = next;
                    }
                }).GetAwaiter().GetResult();
            }
            catch (HttpAddress.CannotRequestException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new IOException("No answer from " + address + ": " + (timeout.IsCancellationRequested
                    ? "it took longer than " + Timeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " seconds"
                    : e.GetBaseException().Message), e);
            }
        }

        private static async Task<Answer> SendAsync(HttpRequestMessage request, CancellationToken timeout)
        {
            // With the content: in .NET Framework, a stalled download can only be cancelled as a part of SendAsync
            using var response = await Client.Value.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout).ConfigureAwait(false);
            var body = response.Content == null ? Array.Empty<byte>() : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var isRedirect = status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
            return new Answer(status,
                response.Content != null && response.Content.Headers.TryGetValues("Content-Type", out var types) ? types.FirstOrDefault() : null,
                response.Headers.TryGetValues("ETag", out var etags) ? etags.FirstOrDefault() : null,
                isRedirect ? response.Headers.Location?.OriginalString : null,
                body);
        }

        private static IOException Failure(string what, HttpAddress address, string? authorization, Answer answer)
        {
            string reason;
            switch (answer.Status)
            {
                case 401:
                    reason = "the server wants a login, or refused the credentials";
                    break;
                case 403:
                    reason = "the server does not allow it";
                    break;
                case 405:
                case 501:
                    reason = "the server does not support it at this address";
                    break;
                case 301:
                case 302:
                case 303:
                case 307:
                case 308:
                    reason = "the server points to another address: "
                        + (answer.Redirect == null ? "(none given)" : Regex.Replace(answer.Redirect, "//[^/?#]*@", "//"));
                    break;
                default:
                    reason = "the server answered with an error";
                    break;
            }
            var detail = Regex.Replace(Encoding.UTF8.GetString(answer.Body, 0, Math.Min(answer.Body.Length, 300)), "[\\x00-\\x20\\x7F]+", " ").Trim();
            var message = "Could not " + what + " " + address.Text + ": " + reason + " (HTTP " + answer.Status + ")";
            // Not a web page, and not a message that repeats the credentials
            var secret = authorization?.Substring(authorization.IndexOf(' ') + 1);
            var show = detail.Length > 0 && detail[0] != '<'
                && (string.IsNullOrEmpty(secret) || detail.IndexOf(secret, StringComparison.Ordinal) < 0);
            return new IOException(message + (show ? ": " + detail : ""));
        }

        // ---------------------------------------------------------------- formats

        /// <summary>By content type; servers of plain files often send a general one, then by name and content as for a file.</summary>
        private static RdfFormat? FormatOf(Answer answer, HttpAddress address)
        {
            switch ((answer.ContentType ?? "").Split(';')[0].Trim().ToLowerInvariant())
            {
                case "text/turtle":
                case "application/x-turtle":
                case "application/turtle":
                    return RdfFormat.Turtle;
                case "application/n-triples":
                    return RdfFormat.NTriples;
                case "application/rdf+xml":
                    return RdfFormat.RdfXml;
                case "application/ld+json":
                    return RdfFormat.JsonLd;
                case "text/html":
                case "application/xhtml+xml":
                    return null; // a login or error page, not a model
                default:
                    return RdfParsers.DetectFormat(IriRepair.DecodeUtf8(answer.Body), address.FormatByName);
            }
        }

        private static string MediaType(RdfFormat format)
        {
            switch (format)
            {
                case RdfFormat.RdfXml:
                    return "application/rdf+xml";
                case RdfFormat.NTriples:
                    return "application/n-triples";
                case RdfFormat.JsonLd:
                    return "application/ld+json";
                default:
                    return "text/turtle; charset=utf-8";
            }
        }
    }
}
