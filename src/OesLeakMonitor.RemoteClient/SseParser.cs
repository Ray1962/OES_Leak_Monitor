using System.Text;

namespace OesLeakMonitor.RemoteClient;

/// <summary>One Server-Sent Events message.</summary>
public sealed class SseMessage
{
    public SseMessage(string? id, string @event, string data)
    {
        Id = id;
        Event = @event;
        Data = data;
    }

    /// <summary>The <c>id:</c> field, or null when the message had none.</summary>
    public string? Id { get; }

    /// <summary>The <c>event:</c> field; <c>message</c> when absent, as the SSE specification says.</summary>
    public string Event { get; }

    public string Data { get; }
}

/// <summary>
/// Reads the SSE wire form one line at a time (without its line break) and returns a message on
/// the blank line that ends it. Comment lines (<c>: …</c>, used as keep-alives) produce nothing.
/// </summary>
public sealed class SseParser
{
    private string? _id;
    private string? _event;
    private StringBuilder? _data;

    public SseMessage? Feed(string line)
    {
        if (line.Length == 0)
        {
            SseMessage? done = _data is null ? null : new SseMessage(_id, _event ?? "message", _data.ToString());
            _id = null;
            _event = null;
            _data = null;
            return done;
        }
        if (line[0] == ':') return null;

        int colon = line.IndexOf(':');
        string field = colon < 0 ? line : line.Substring(0, colon);
        string value = colon < 0 ? "" : line.Substring(colon + 1);
        if (value.Length > 0 && value[0] == ' ') value = value.Substring(1);

        switch (field)
        {
            case "id": _id = value; break;
            case "event": _event = value; break;
            case "data":
                if (_data is null) _data = new StringBuilder(value);
                else _data.Append('\n').Append(value);
                break;
        }
        return null;
    }
}
