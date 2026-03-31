using System.Text.Json;
using MyCrowSoft.Core.Agents;
using MyCrowSoft.Core.Skills;
using Octokit;

namespace MyCrowSoft.Skills.GitHub;

/// <summary>
/// GitHub skill — maps to OpenClaw's GitHub skill.
/// Provides full GitHub API access: repos, issues, PRs, search, commits, releases, gists.
///
/// Actions mirror OpenClaw's SKILL.md:
///   - repos.list, repos.get, repos.create
///   - issues.list, issues.get, issues.create, issues.comment
///   - pr.list, pr.get, pr.create, pr.merge, pr.review, pr.diff
///   - search.code, search.issues, search.repos
///   - commits.list, commits.get
///   - releases.list, releases.create
///   - gist.create
///
/// Auth: uses GITHUB_TOKEN env var or token from ~/.mycrowsoft/credentials/github.
/// </summary>
public sealed class GitHubSkill : CrowSkillBase
{
    private readonly Lazy<GitHubClient> _client;

    public override string Name => "github";
    public override string Description =>
        "Interact with GitHub — manage repos, issues, PRs, search code, view commits, create releases and gists.";
    public override string Category => "development";

    protected override string InputSchema => """
    {
        "type": "object",
        "properties": {
            "action": {
                "type": "string",
                "enum": [
                    "repos.list", "repos.get", "repos.create",
                    "issues.list", "issues.get", "issues.create", "issues.comment",
                    "pr.list", "pr.get", "pr.create", "pr.merge", "pr.review", "pr.diff",
                    "search.code", "search.issues", "search.repos",
                    "commits.list", "commits.get",
                    "releases.list", "releases.create",
                    "gist.create"
                ],
                "description": "GitHub action to perform"
            },
            "owner": { "type": "string", "description": "Repository owner" },
            "repo": { "type": "string", "description": "Repository name" },
            "number": { "type": "integer", "description": "Issue or PR number" },
            "title": { "type": "string", "description": "Title for new issue/PR/release" },
            "body": { "type": "string", "description": "Body/description text" },
            "head": { "type": "string", "description": "PR head branch" },
            "base": { "type": "string", "description": "PR base branch (default: main)" },
            "query": { "type": "string", "description": "Search query" },
            "state": { "type": "string", "enum": ["open", "closed", "all"], "description": "Filter by state" },
            "sha": { "type": "string", "description": "Commit SHA" },
            "tag": { "type": "string", "description": "Release tag name" },
            "filename": { "type": "string", "description": "Gist filename" },
            "content": { "type": "string", "description": "Gist content" },
            "event": { "type": "string", "enum": ["APPROVE", "REQUEST_CHANGES", "COMMENT"], "description": "PR review event" },
            "perPage": { "type": "integer", "description": "Results per page (default: 10, max: 30)" }
        },
        "required": ["action"]
    }
    """;

    public GitHubSkill()
    {
        _client = new Lazy<GitHubClient>(() =>
        {
            var client = new GitHubClient(new ProductHeaderValue("MyCrowSoft"));

            var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN")
                ?? LoadTokenFromCredentials();

            if (token is not null)
                client.Credentials = new Credentials(token);

            return client;
        });
    }

    public override async Task<SkillResult> ExecuteAsync(SkillContext context, CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(context.Input);
            var root = doc.RootElement;
            var action = root.GetProperty("action").GetString()!;

            return action switch
            {
                "repos.list" => await ReposListAsync(root),
                "repos.get" => await ReposGetAsync(root),
                "repos.create" => await ReposCreateAsync(root),
                "issues.list" => await IssuesListAsync(root),
                "issues.get" => await IssuesGetAsync(root),
                "issues.create" => await IssuesCreateAsync(root),
                "issues.comment" => await IssuesCommentAsync(root),
                "pr.list" => await PrListAsync(root),
                "pr.get" => await PrGetAsync(root),
                "pr.create" => await PrCreateAsync(root),
                "pr.merge" => await PrMergeAsync(root),
                "pr.review" => await PrReviewAsync(root),
                "pr.diff" => await PrDiffAsync(root),
                "search.code" => await SearchCodeAsync(root),
                "search.issues" => await SearchIssuesAsync(root),
                "search.repos" => await SearchReposAsync(root),
                "commits.list" => await CommitsListAsync(root),
                "commits.get" => await CommitsGetAsync(root),
                "releases.list" => await ReleasesListAsync(root),
                "releases.create" => await ReleasesCreateAsync(root),
                "gist.create" => await GistCreateAsync(root),
                _ => Fail($"Unknown action: {action}"),
            };
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid input: {ex.Message}");
        }
        catch (AuthorizationException)
        {
            return Fail("GitHub authentication failed. Set GITHUB_TOKEN env var or add token to ~/.mycrowsoft/credentials/github.");
        }
        catch (NotFoundException ex)
        {
            return Fail($"Not found: {ex.Message}");
        }
        catch (ApiException ex)
        {
            return Fail($"GitHub API error: {ex.Message}");
        }
    }

    // ?? Repos ??????????????????????????????????????????????

    private async Task<SkillResult> ReposListAsync(JsonElement root)
    {
        var owner = GetOptional(root, "owner");
        var perPage = GetPerPage(root);

        var repos = owner is not null
            ? await _client.Value.Repository.GetAllForUser(owner, new ApiOptions { PageSize = perPage, PageCount = 1 })
            : await _client.Value.Repository.GetAllForCurrent(new ApiOptions { PageSize = perPage, PageCount = 1 });

        var lines = repos.Select(r =>
            $"- **{r.FullName}** ?{r.StargazersCount} ??{r.ForksCount} — {r.Description ?? "(no description)"}");
        return Ok($"Repositories ({repos.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> ReposGetAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var r = await _client.Value.Repository.Get(owner, repo);
        return Ok($"""
            **{r.FullName}**
            Description: {r.Description ?? "—"}
            Language: {r.Language ?? "—"}
            Stars: {r.StargazersCount} | Forks: {r.ForksCount} | Open Issues: {r.OpenIssuesCount}
            Default branch: {r.DefaultBranch}
            Created: {r.CreatedAt:yyyy-MM-dd} | Updated: {r.UpdatedAt:yyyy-MM-dd}
            URL: {r.HtmlUrl}
            """);
    }

    private async Task<SkillResult> ReposCreateAsync(JsonElement root)
    {
        var name = root.GetProperty("repo").GetString()!;
        var desc = GetOptional(root, "body") ?? "";
        var newRepo = new NewRepository(name) { Description = desc, AutoInit = true };
        var r = await _client.Value.Repository.Create(newRepo);
        return Ok($"Repository created: {r.FullName} — {r.HtmlUrl}");
    }

    // ?? Issues ?????????????????????????????????????????????

    private async Task<SkillResult> IssuesListAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var state = GetOptional(root, "state") ?? "open";
        var perPage = GetPerPage(root);

        var request = new RepositoryIssueRequest
        {
            State = state switch
            {
                "closed" => ItemStateFilter.Closed,
                "all" => ItemStateFilter.All,
                _ => ItemStateFilter.Open,
            },
        };

        var issues = await _client.Value.Issue.GetAllForRepository(owner, repo, request,
            new ApiOptions { PageSize = perPage, PageCount = 1 });

        // Filter out PRs (GitHub API returns PRs as issues)
        var realIssues = issues.Where(i => i.PullRequest is null).ToList();
        var lines = realIssues.Select(i =>
            $"- #{i.Number} [{i.State}] {i.Title} (by @{i.User.Login}, {i.Comments} comments)");
        return Ok($"Issues ({realIssues.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> IssuesGetAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var number = root.GetProperty("number").GetInt32();
        var issue = await _client.Value.Issue.Get(owner, repo, number);
        return Ok($"""
            **#{issue.Number}: {issue.Title}** [{issue.State}]
            Author: @{issue.User.Login} | Created: {issue.CreatedAt:yyyy-MM-dd}
            Labels: {string.Join(", ", issue.Labels.Select(l => l.Name))}
            Assignees: {string.Join(", ", issue.Assignees.Select(a => $"@{a.Login}"))}
            Comments: {issue.Comments}

            {issue.Body ?? "(no description)"}
            """);
    }

    private async Task<SkillResult> IssuesCreateAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var title = root.GetProperty("title").GetString()!;
        var body = GetOptional(root, "body");
        var issue = await _client.Value.Issue.Create(owner, repo, new NewIssue(title) { Body = body });
        return Ok($"Issue created: #{issue.Number} — {issue.HtmlUrl}");
    }

    private async Task<SkillResult> IssuesCommentAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var number = root.GetProperty("number").GetInt32();
        var body = root.GetProperty("body").GetString()!;
        var comment = await _client.Value.Issue.Comment.Create(owner, repo, number, body);
        return Ok($"Comment added to #{number}: {comment.HtmlUrl}");
    }

    // ?? Pull Requests ??????????????????????????????????????

    private async Task<SkillResult> PrListAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var state = GetOptional(root, "state") ?? "open";
        var perPage = GetPerPage(root);

        var prs = await _client.Value.PullRequest.GetAllForRepository(owner, repo,
            new PullRequestRequest
            {
                State = state switch
                {
                    "closed" => ItemStateFilter.Closed,
                    "all" => ItemStateFilter.All,
                    _ => ItemStateFilter.Open,
                },
            },
            new ApiOptions { PageSize = perPage, PageCount = 1 });

        var lines = prs.Select(p =>
            $"- #{p.Number} [{p.State}] {p.Title} ({p.Head.Ref} ? {p.Base.Ref}, by @{p.User.Login})");
        return Ok($"Pull Requests ({prs.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> PrGetAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var number = root.GetProperty("number").GetInt32();
        var pr = await _client.Value.PullRequest.Get(owner, repo, number);
        return Ok($"""
            **PR #{pr.Number}: {pr.Title}** [{pr.State}]
            Author: @{pr.User.Login} | {pr.Head.Ref} ? {pr.Base.Ref}
            Created: {pr.CreatedAt:yyyy-MM-dd} | Mergeable: {pr.Mergeable}
            +{pr.Additions} ?{pr.Deletions} | {pr.ChangedFiles} files changed
            Reviews: {pr.RequestedReviewers.Count} requested
            Comments: {pr.Comments}

            {pr.Body ?? "(no description)"}
            """);
    }

    private async Task<SkillResult> PrCreateAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var title = root.GetProperty("title").GetString()!;
        var head = root.GetProperty("head").GetString()!;
        var baseBranch = GetOptional(root, "base") ?? "main";
        var body = GetOptional(root, "body");

        var pr = await _client.Value.PullRequest.Create(owner, repo,
            new NewPullRequest(title, head, baseBranch) { Body = body });
        return Ok($"PR created: #{pr.Number} — {pr.HtmlUrl}");
    }

    private async Task<SkillResult> PrMergeAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var number = root.GetProperty("number").GetInt32();
        var result = await _client.Value.PullRequest.Merge(owner, repo, number, new MergePullRequest());
        return result.Merged
            ? Ok($"PR #{number} merged successfully. SHA: {result.Sha}")
            : Fail($"PR #{number} could not be merged: {result.Message}");
    }

    private async Task<SkillResult> PrReviewAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var number = root.GetProperty("number").GetInt32();
        var body = GetOptional(root, "body") ?? "";
        var eventStr = GetOptional(root, "event") ?? "COMMENT";

        var reviewEvent = eventStr.ToUpperInvariant() switch
        {
            "APPROVE" => PullRequestReviewEvent.Approve,
            "REQUEST_CHANGES" => PullRequestReviewEvent.RequestChanges,
            _ => PullRequestReviewEvent.Comment,
        };

        var review = await _client.Value.PullRequest.Review.Create(owner, repo, number,
            new PullRequestReviewCreate { Body = body, Event = reviewEvent });
        return Ok($"Review submitted on PR #{number}: {review.State}");
    }

    private async Task<SkillResult> PrDiffAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var number = root.GetProperty("number").GetInt32();
        var files = await _client.Value.PullRequest.Files(owner, repo, number);

        var lines = files.Select(f =>
            $"--- {f.FileName} (+{f.Additions} ?{f.Deletions} | {f.Status})\n{(f.Patch?.Length > 500 ? f.Patch[..500] + "\n... (truncated)" : f.Patch)}");
        return Ok($"PR #{number} diff ({files.Count} files):\n\n{string.Join("\n\n", lines)}");
    }

    // ?? Search ?????????????????????????????????????????????

    private async Task<SkillResult> SearchCodeAsync(JsonElement root)
    {
        var query = root.GetProperty("query").GetString()!;
        var result = await _client.Value.Search.SearchCode(new SearchCodeRequest(query) { PerPage = GetPerPage(root) });
        var lines = result.Items.Select(i => $"- {i.Repository.FullName}/{i.Path}");
        return Ok($"Code search results ({result.TotalCount} total):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> SearchIssuesAsync(JsonElement root)
    {
        var query = root.GetProperty("query").GetString()!;
        var result = await _client.Value.Search.SearchIssues(new SearchIssuesRequest(query) { PerPage = GetPerPage(root) });
        var lines = result.Items.Select(i => $"- #{i.Number} [{i.State}] {i.Title} ({i.Repository.FullName})");
        return Ok($"Issue search results ({result.TotalCount} total):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> SearchReposAsync(JsonElement root)
    {
        var query = root.GetProperty("query").GetString()!;
        var result = await _client.Value.Search.SearchRepo(new SearchRepositoriesRequest(query) { PerPage = GetPerPage(root) });
        var lines = result.Items.Select(r =>
            $"- **{r.FullName}** ?{r.StargazersCount} — {r.Description ?? "(no description)"}");
        return Ok($"Repo search results ({result.TotalCount} total):\n{string.Join('\n', lines)}");
    }

    // ?? Commits ????????????????????????????????????????????

    private async Task<SkillResult> CommitsListAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var perPage = GetPerPage(root);
        var commits = await _client.Value.Repository.Commit.GetAll(owner, repo,
            new ApiOptions { PageSize = perPage, PageCount = 1 });
        var lines = commits.Select(c =>
            $"- `{c.Sha[..7]}` {c.Commit.Message.Split('\n')[0]} (by @{c.Author?.Login ?? c.Commit.Author.Name}, {c.Commit.Author.Date:yyyy-MM-dd})");
        return Ok($"Commits ({commits.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> CommitsGetAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var sha = root.GetProperty("sha").GetString()!;
        var commit = await _client.Value.Repository.Commit.Get(owner, repo, sha);
        return Ok($"""
            **Commit `{commit.Sha[..7]}`**
            Author: @{commit.Author?.Login ?? commit.Commit.Author.Name}
            Date: {commit.Commit.Author.Date:yyyy-MM-dd HH:mm}
            Message: {commit.Commit.Message}
            +{commit.Stats.Additions} ?{commit.Stats.Deletions} | {commit.Files.Count} files changed
            """);
    }

    // ?? Releases ???????????????????????????????????????????

    private async Task<SkillResult> ReleasesListAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var releases = await _client.Value.Repository.Release.GetAll(owner, repo,
            new ApiOptions { PageSize = GetPerPage(root), PageCount = 1 });
        var lines = releases.Select(r =>
            $"- **{r.TagName}** — {r.Name ?? "(untitled)"} ({r.CreatedAt:yyyy-MM-dd}){(r.Prerelease ? " [pre-release]" : "")}");
        return Ok($"Releases ({releases.Count}):\n{string.Join('\n', lines)}");
    }

    private async Task<SkillResult> ReleasesCreateAsync(JsonElement root)
    {
        var (owner, repo) = GetOwnerRepo(root);
        var tag = root.GetProperty("tag").GetString()!;
        var title = GetOptional(root, "title") ?? tag;
        var body = GetOptional(root, "body");

        var release = await _client.Value.Repository.Release.Create(owner, repo,
            new NewRelease(tag) { Name = title, Body = body });
        return Ok($"Release created: {release.TagName} — {release.HtmlUrl}");
    }

    // ?? Gists ??????????????????????????????????????????????

    private async Task<SkillResult> GistCreateAsync(JsonElement root)
    {
        var filename = GetOptional(root, "filename") ?? "snippet.txt";
        var content = root.GetProperty("content").GetString()!;
        var description = GetOptional(root, "body") ?? "";

        var gist = new NewGist { Description = description, Public = false };
        gist.Files.Add(filename, content);
        var created = await _client.Value.Gist.Create(gist);
        return Ok($"Gist created: {created.HtmlUrl}");
    }

    // ?? Helpers ?????????????????????????????????????????????

    private static (string owner, string repo) GetOwnerRepo(JsonElement root)
    {
        var owner = root.GetProperty("owner").GetString()
            ?? throw new ArgumentException("Missing 'owner'");
        var repo = root.GetProperty("repo").GetString()
            ?? throw new ArgumentException("Missing 'repo'");
        return (owner, repo);
    }

    private static string? GetOptional(JsonElement root, string property) =>
        root.TryGetProperty(property, out var val) ? val.GetString() : null;

    private static int GetPerPage(JsonElement root) =>
        root.TryGetProperty("perPage", out var pp) ? Math.Clamp(pp.GetInt32(), 1, 30) : 10;

    private static string? LoadTokenFromCredentials()
    {
        var home = Environment.GetEnvironmentVariable("MYCROWSOFT_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mycrowsoft");
        var tokenPath = Path.Combine(home, "credentials", "github");
        return File.Exists(tokenPath) ? File.ReadAllText(tokenPath).Trim() : null;
    }
}
