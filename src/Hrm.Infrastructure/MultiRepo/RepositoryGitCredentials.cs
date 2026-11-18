using System.Diagnostics;

namespace Hrm.Infrastructure.MultiRepo;

/// <summary>Host-only credential scope. Never serialize it or pass it to an AI sandbox.</summary>
internal sealed class RepositoryGitCredentials
{
    private static readonly AsyncLocal<RepositoryGitCredentials?> Slot = new();
    private readonly string _token;
    private readonly string _path;
    private readonly IReadOnlyList<string> _variables;
    private readonly bool _readOnly;

    private RepositoryGitCredentials(
        string token,
        string path,
        IReadOnlyList<string> variables,
        bool readOnly
    )
    {
        _token = token;
        _path = path;
        _variables = variables;
        _readOnly = readOnly;
    }

    internal static IDisposable Enter(
        string token,
        string path,
        IReadOnlyList<string> variables,
        bool readOnly
    )
    {
        var previous = Slot.Value;
        Slot.Value = new(token, path, variables, readOnly);
        return new Restore(previous);
    }

    internal static void Configure(ProcessStartInfo process, IReadOnlyList<string> args)
    {
        var scope = Slot.Value;
        if (scope is null)
            return;
        if (scope._readOnly && args.Contains("push"))
            throw new InvalidOperationException("Readonly repository cannot push.");
        foreach (var name in scope._variables)
            process.Environment.Remove(name);
        process.Environment["HRM_BOUND_GIT_TOKEN"] = scope._token;
        process.Environment["HRM_BOUND_GIT_PATH"] = scope._path;
        process.Environment["GIT_ASKPASS"] = "false";
        process.Environment["SSH_ASKPASS"] = "false";
        // Git credential protocol includes the exact path because useHttpPath is set. No shell interpolation of values.
        const string helper =
            "!f() { test \"$1\" = get || exit 0; protocol=; host=; path=; while IFS= read -r line && test -n \"$line\"; do case \"$line\" in protocol=*) protocol=${line#protocol=};; host=*) host=${line#host=};; path=*) path=${line#path=};; esac; done; test \"$protocol\" = https && test \"$host\" = github.com || exit 0; case \"$path\" in \"$HRM_BOUND_GIT_PATH\"|\"$HRM_BOUND_GIT_PATH.git\") printf 'username=x-access-token\\npassword=%s\\n' \"$HRM_BOUND_GIT_TOKEN\";; esac; }; f";
        foreach (
            var value in new[]
            {
                "-c",
                "credential.helper=",
                "-c",
                "credential.helper=" + helper,
                "-c",
                "credential.useHttpPath=true",
                "-c",
                "http.followRedirects=false",
            }
        )
            process.ArgumentList.Add(value);
    }

    private sealed class Restore(RepositoryGitCredentials? previous) : IDisposable
    {
        public void Dispose() => Slot.Value = previous;
    }
}
