using System.Text.Json;
using System.Text.Json.Nodes;

namespace Photino.NET;

/// <summary>Defines the methods a web page may call on one named object.</summary>
public sealed class PhotinoWebObject
{
    private readonly Dictionary<string, Func<JsonElement, JsonNode>> _methods = new(StringComparer.Ordinal);
    private readonly JsonSerializerOptions _json;
    private bool _sealed;

    private readonly Action<Exception> _reportFailure;

    internal PhotinoWebObject(JsonSerializerOptions options, Action<Exception> reportFailure)
    {
        _json = options;
        _reportFailure = reportFailure;
    }

    private JsonNode InvokeHandler(Func<JsonNode> invoke)
    {
        try
        {
            return invoke();
        }
        catch (Exception error)
        {
            _reportFailure?.Invoke(error);
            throw;
        }
    }

    /// <summary>Registers a synchronous method with no arguments.</summary>
    public void Method<TResult>(string name, Func<TResult> method)
    {
        RequireSynchronous(method, typeof(TResult));
        Add(name, 0, _ => InvokeHandler(() => JsonSerializer.SerializeToNode(method(), _json)));
    }

    /// <summary>Registers a synchronous method with one JSON argument.</summary>
    public void Method<T, TResult>(string name, Func<T, TResult> method)
    {
        RequireSynchronous(method, typeof(TResult));
        Add(name, 1, args =>
        {
            var value = args[0].Deserialize<T>(_json);
            return InvokeHandler(() => JsonSerializer.SerializeToNode(method(value), _json));
        });
    }

    /// <summary>Registers a synchronous method with two JSON arguments.</summary>
    public void Method<T1, T2, TResult>(string name, Func<T1, T2, TResult> method)
    {
        RequireSynchronous(method, typeof(TResult));
        Add(name, 2, args =>
        {
            var first = args[0].Deserialize<T1>(_json);
            var second = args[1].Deserialize<T2>(_json);
            return InvokeHandler(() => JsonSerializer.SerializeToNode(method(first, second), _json));
        });
    }

    private JsonNode InvokeCommand(Action command) => InvokeHandler(() =>
    {
        command();
        return null;
    });

    /// <summary>Registers a synchronous command with no return value.</summary>
    public void Command(string name, Action method)
    {
        RequireSynchronous(method, typeof(void));
        Add(name, 0, _ => InvokeCommand(method));
    }

    /// <summary>Registers a synchronous command with one JSON argument.</summary>
    public void Command<T>(string name, Action<T> method)
    {
        RequireSynchronous(method, typeof(void));
        Add(name, 1, args =>
        {
            var value = args[0].Deserialize<T>(_json);
            return InvokeCommand(() => method(value));
        });
    }

    /// <summary>Registers a synchronous command with two JSON arguments.</summary>
    public void Command<T1, T2>(string name, Action<T1, T2> method)
    {
        RequireSynchronous(method, typeof(void));
        Add(name, 2, args =>
        {
            var first = args[0].Deserialize<T1>(_json);
            var second = args[1].Deserialize<T2>(_json);
            return InvokeCommand(() => method(first, second));
        });
    }

    private static void RequireSynchronous(Delegate method, Type result)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (typeof(Task).IsAssignableFrom(result) || result == typeof(ValueTask) ||
            (result.IsGenericType && result.GetGenericTypeDefinition() == typeof(ValueTask<>)) ||
            (result == typeof(void) && method.Method.IsDefined(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute), false)))
            throw new ArgumentException("Web object handlers must complete synchronously.", nameof(method));
    }

    private void Add(string name, int count, Func<JsonElement, JsonNode> invoke)
    {
        if (_sealed) throw new InvalidOperationException("Web object registration has finished.");
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name == "then") throw new ArgumentException("JavaScript reserves then for promises.", nameof(name));
        _methods.Add(name, args => args.ValueKind == JsonValueKind.Array && args.GetArrayLength() == count
            ? invoke(args) : throw new ArgumentException("Incorrect argument count."));
    }

    internal void Seal() => _sealed = true;
    internal bool TryGetMethod(string name, out Func<JsonElement, JsonNode> method) =>
        _methods.TryGetValue(name, out method);
}

internal sealed class PhotinoWebObjectRegistry
{
    private readonly Dictionary<(Uri Origin, string Name), PhotinoWebObject> _webObjects = new();

    internal void Register(Uri origin, string name, Action<PhotinoWebObject> configure, JsonSerializerOptions jsonOptions, Action<Exception> reportFailure = null)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!origin.IsAbsoluteUri || origin.IsFile || origin.Host.Length == 0 || origin.UserInfo.Length != 0 ||
            origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("Specify an absolute origin with a host and no path, query, credentials, or fragment.", nameof(origin));
        if (name == "then") throw new ArgumentException("JavaScript reserves then for promises.", nameof(name));
        var api = new PhotinoWebObject(jsonOptions ?? JsonSerializerOptions.Default, reportFailure);
        configure(api);
        api.Seal();
        _webObjects.Add((origin, name), api);
    }

    internal string DispatchWebObjectCall(string source, string request)
    {
        const string unavailable = "{\"error\":\"Method unavailable\"}";
        try
        {
            var origin = new PhotinoWebMessageReceivedEventArgs(string.Empty, source).Origin;
            if (origin == null || request == null) return unavailable;
            using var document = JsonDocument.Parse(request);
            var call = document.RootElement;
            var name = call.GetProperty("object").GetString();
            var member = call.GetProperty("method").GetString();
            if (name == null || member == null || !_webObjects.TryGetValue((origin, name), out var api) ||
                !api.TryGetMethod(member, out var method)) return unavailable;
            var result = method(call.GetProperty("args"));
            return new JsonObject { ["value"] = result }.ToJsonString();
        }
        catch (Exception)
        {
            // The page receives no exception details from the host.
            return "{\"error\":\"Object call failed\"}";
        }
    }
}
