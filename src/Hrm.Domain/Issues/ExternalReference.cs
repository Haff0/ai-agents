using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Hrm.Domain.Issues;

public sealed record ExternalReference(string System, string Key, string Url, string Connection)
{
    public string SourceHash => Hash(System, Key);
    public static string Hash(string system, string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(system + "\0" + key))).ToLowerInvariant();
    public void Validate()
    {
        if (System is not ("github" or "jira") || string.IsNullOrWhiteSpace(Key) || Key.Length > 256
            || !Regex.IsMatch(Connection, "^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)
            || !Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0
            || !uri.IsDefaultPort || uri.Query.Length > 0 || uri.Fragment.Length > 0 || Url.Length > 1024)
            throw new ArgumentException("Invalid external issue reference.");
        string expected;
        if (System == "github")
        {
            if (!Regex.IsMatch(Key, "^[a-z0-9_.-]+/[a-z0-9_.-]+#[1-9][0-9]{0,9}$", RegexOptions.NonBacktracking))
                throw new ArgumentException("Invalid canonical GitHub issue key.");
            var split = Key.LastIndexOf('#');
            expected = "https://github.com/" + Key[..split] + "/issues/" + Key[(split + 1)..];
        }
        else
        {
            if (!Regex.IsMatch(Key, "^[a-z0-9-]+[.]atlassian[.]net:[A-Z][A-Z0-9_]{0,63}-[1-9][0-9]{0,18}$", RegexOptions.NonBacktracking))
                throw new ArgumentException("Invalid canonical Jira issue key.");
            var split = Key.IndexOf(':');
            expected = "https://" + Key[..split] + "/browse/" + Key[(split + 1)..];
        }
        if (!string.Equals(uri.AbsoluteUri, expected, StringComparison.Ordinal))
            throw new ArgumentException("External URL does not match its canonical issue key.");
    }
}
