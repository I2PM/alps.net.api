// A small imitation of a triple store (SPARQL 1.1 Graph Store Protocol) that can misbehave. It reads the requests from
// the socket itself, so that the tests see exactly what was sent.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Alps.Api.Tests;

internal sealed class ModelServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentDictionary<TcpClient, bool> connections = new();
    private volatile bool stopped;
    private volatile Exception? failure;

    public ModelServer()
    {
        listener.Start();
        Base = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        // threads of their own: the tests must not depend on a free thread in the pool
        new Thread(Accept) { IsBackground = true }.Start();
    }

    public string Base { get; }

    /// <summary>Stored models as N-Triples lines, by request target.</summary>
    public ConcurrentDictionary<string, string[]> Models { get; } = new();

    public Dictionary<string, string> PlainFiles { get; } = new();

    /// <summary>"METHOD target", with " [login]" if there was an Authorization header.</summary>
    public ConcurrentQueue<string> Requests { get; private set; } = new();

    /// <summary>The headers of all requests.</summary>
    public ConcurrentQueue<Dictionary<string, string>> Headers { get; } = new();

    public bool ETags { get; set; }

    /// <summary>The Authorization header it wants.</summary>
    public string? Login { get; set; }

    public int PutStatus { get; set; } = 204;

    public string ErrorText { get; set; } = "disk\nfull";

    public Action BeforePut { get; set; } = () => { };

    public Action AfterPut { get; set; } = () => { };

    public bool RewritesValues { get; set; }

    /// <summary>Closes every connection after the answer, without announcing it.</summary>
    public bool ClosesConnections { get; set; }

    public void ClearRequests() => Requests = new ConcurrentQueue<string>();

    public void Stop()
    {
        stopped = true;
        listener.Stop();
        foreach (var c in connections.Keys) c.Close();
    }

    public void Dispose()
    {
        Stop();
        if (failure != null) throw new InvalidOperationException("The server failed: " + failure.Message, failure);
    }

    private void Accept()
    {
        while (!stopped)
        {
            TcpClient client;
            try
            {
                client = listener.AcceptTcpClient();
            }
            catch (Exception) when (stopped)
            {
                return;
            }
            connections[client] = true;
            new Thread(() => Serve(client)) { IsBackground = true }.Start();
        }
    }

    private void Serve(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                while (Handle(stream) && !ClosesConnections)
                {
                }
            }
        }
        catch (Exception e) when (stopped || e is IOException || e is ObjectDisposedException || e is SocketException)
        {
            // the connection was closed
        }
        catch (Exception e)
        {
            failure = e;
        }
        finally
        {
            connections.TryRemove(client, out _);
        }
    }

    private static string? ReadLine(Stream stream)
    {
        var line = new StringBuilder();
        while (true)
        {
            var b = stream.ReadByte();
            if (b < 0) return null;
            if (b == '\n') return line.ToString().TrimEnd('\r');
            line.Append((char)b);
        }
    }

    private bool Handle(Stream stream)
    {
        var first = ReadLine(stream);
        if (first == null) return false;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var line = ReadLine(stream); !string.IsNullOrEmpty(line); line = ReadLine(stream))
        {
            var colon = line!.IndexOf(':');
            headers[line.Substring(0, colon)] = line.Substring(colon + 1).Trim();
        }
        var length = headers.TryGetValue("Content-Length", out var l) ? int.Parse(l, CultureInfo.InvariantCulture) : 0;
        var body = new byte[length];
        for (var n = 0; n < length;)
        {
            var read = stream.Read(body, n, length - n);
            if (read <= 0) return false;
            n += read;
        }
        var parts = first.Split(' ');
        var (method, key) = (parts[0], parts[1]);
        headers.TryGetValue("Authorization", out var auth);
        Headers.Enqueue(headers);
        Requests.Enqueue(method + " " + key + (auth == null ? "" : " [login]"));
        if (key.StartsWith("/moved", StringComparison.Ordinal))
        {
            Answer(stream, 307, null, "", "Location: " + Base + key.Substring(6));
        }
        else if (key == "/loop")
        {
            Answer(stream, 302, null, "", "Location: /loop");
        }
        else if (key == "/slow")
        {
            // the headers and a part of the answer, then nothing
            var start = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/turtle\r\nContent-Length: 1000\r\n\r\n# wait");
            stream.Write(start, 0, start.Length);
            stream.ReadByte();
            return false;
        }
        else if (Login != null && Login != auth)
        {
            Answer(stream, 401, "text/html", "<html>login</html>");
        }
        else if (method == "PUT")
        {
            BeforePut();
            if (headers.TryGetValue("If-Match", out var expected) && expected != ETag(key))
            {
                Answer(stream, 412, "text/plain", "changed");
            }
            else if (PutStatus != 204)
            {
                Answer(stream, PutStatus, "text/plain", ErrorText);
            }
            else
            {
                Put(key, body, headers["Content-Type"]);
                Answer(stream, 204, null, "");
            }
        }
        else if (PlainFiles.TryGetValue(key, out var file))
        {
            Answer(stream, 200, "text/plain; charset=utf-8", file);
        }
        else if (Models.TryGetValue(key, out var lines))
        {
            // a triple store keeps no order
            Answer(stream, 200, "application/n-triples", string.Join("\n", lines.OrderBy(_ => Guid.NewGuid())) + "\n",
                ETags ? "ETag: " + ETag(key) : null);
        }
        else
        {
            Answer(stream, 404, "text/plain", "no such graph");
        }
        return true;
    }

    private static void Answer(Stream stream, int status, string? type, string text, string? header = null)
    {
        var body = new UTF8Encoding(false).GetBytes(text);
        var head = "HTTP/1.1 " + status + " Status\r\n" + (type == null ? "" : "Content-Type: " + type + "\r\n")
            + (header == null ? "" : header + "\r\n") + (status == 204 ? "" : "Content-Length: " + body.Length + "\r\n") + "\r\n";
        var bytes = Encoding.ASCII.GetBytes(head).Concat(body).ToArray();
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private string ETag(string key) => Models.TryGetValue(key, out var lines)
        ? "\"" + StringComparer.Ordinal.GetHashCode(string.Join("\n", lines)).ToString(CultureInfo.InvariantCulture) + "\""
        : "\"none\"";

    private void Put(string key, byte[] body, string type)
    {
        if (type != "text/turtle; charset=utf-8") throw new InvalidOperationException("Content-Type: " + type);
        var doc = PassDocument.Parse(body, new ParseOptions { Format = RdfFormat.Turtle, BaseIri = "http://example.org/m" });
        var lines = doc.Serialize(RdfFormat.NTriples, Links.AsStated).Trim();
        if (RewritesValues) // as Oxigraph does
        {
            lines = lines.Replace("\"PT0H30M\"", "\"PT30M\"").Replace("XMLSchema#positiveInteger", "XMLSchema#integer");
        }
        Models[key] = lines.Replace("\r", "").Split('\n');
        AfterPut();
    }

    /// <summary>Someone else adds a comment to the customer of a stored model.</summary>
    public void Comment(string key, string text) => Models[key] = Models[key].Concat(new[]
    {
        "<http://example.org/m#Customer> <http://www.w3.org/2000/01/rdf-schema#comment> \"" + text + "\" .",
    }).ToArray();
}
