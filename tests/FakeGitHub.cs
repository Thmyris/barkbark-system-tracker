// A stand-in for GitHub's API on 127.0.0.1, for the update tests: one release, its files, and
// (like a private repository) "not found" for a request without the token when RequireToken is set.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

sealed class FakeGitHub : IDisposable
{
    readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    readonly Thread thread;
    volatile bool stopping;
    public readonly List<string> Requests = new List<string>();   // "GET /path auth=yes|no"
    public string Token = "testtoken";
    public bool RequireToken = true;
    public string Tag = "v9.9";
    public string Notes = "- Faster\n- Better";
    public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();   // asset name -> bytes

    public FakeGitHub()
    {
        listener.Start();
        thread = new Thread(Serve);
        thread.IsBackground = true;
        thread.Start();
    }

    public string Base { get { return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port; } }

    void Serve()
    {
        while (!stopping)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); }
            catch (Exception) { return; }
            try { Handle(c); } catch (Exception) { }
            finally { c.Close(); }
        }
    }

    void Handle(TcpClient c)
    {
        NetworkStream s = c.GetStream();
        StreamReader r = new StreamReader(s, Encoding.ASCII);
        string first = r.ReadLine() ?? "";
        bool auth = false;
        string line;
        while (!string.IsNullOrEmpty(line = r.ReadLine()))
            if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase) && line.EndsWith("Bearer " + Token)) auth = true;
        string[] parts = first.Split(' ');
        string path = parts.Length > 1 ? parts[1] : "/";
        lock (Requests) Requests.Add(path + " auth=" + (auth ? "yes" : "no"));
        if (RequireToken && !auth) { Send(s, 404, "application/json", Encoding.UTF8.GetBytes("{\"message\":\"Not Found\"}")); return; }
        if (path.EndsWith("/releases/latest")) { Send(s, 200, "application/json", Encoding.UTF8.GetBytes(ReleaseJson())); return; }
        foreach (KeyValuePair<string, byte[]> f in Files)
            if (path == "/api-assets/" + f.Key || path == "/download/" + f.Key) { Send(s, 200, "application/octet-stream", f.Value); return; }
        Send(s, 404, "text/plain", Encoding.UTF8.GetBytes("no such file"));
    }

    string ReleaseJson()
    {
        StringBuilder assets = new StringBuilder();
        foreach (KeyValuePair<string, byte[]> f in Files)
        {
            if (assets.Length > 0) assets.Append(',');
            assets.AppendFormat("{{\"name\":\"{0}\",\"url\":\"{1}/api-assets/{0}\",\"browser_download_url\":\"{1}/download/{0}\",\"size\":{2}}}",
                f.Key, Base, f.Value.Length);
        }
        return "{\"tag_name\":\"" + Tag + "\",\"html_url\":\"" + Base + "/release\",\"body\":\"" + Notes.Replace("\n", "\\n") + "\",\"assets\":[" + assets + "]}";
    }

    static void Send(NetworkStream s, int code, string type, byte[] body)
    {
        string head = "HTTP/1.1 " + code + (code == 200 ? " OK" : " Not Found") + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
        byte[] h = Encoding.ASCII.GetBytes(head);
        s.Write(h, 0, h.Length);
        s.Write(body, 0, body.Length);
        s.Flush();
    }

    public void Dispose()
    {
        stopping = true;
        listener.Stop();
    }
}
