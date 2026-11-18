using System.Net.Http.Headers;

namespace Hrm.Infrastructure.GitHost;

/// <summary>Shared GitHub REST contract for PR publishing (011) and issue intake (029).</summary>
public static class GitHubApiHeaders
{
    public static void Apply(HttpRequestMessage request, string token, string userAgent)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd(userAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
    }
}
