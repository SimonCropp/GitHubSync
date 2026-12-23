using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// An in-memory GitHub, that is used by the real <see cref="GitHubGateway"/>.
/// </summary>
public class FakeGitHub :
    HttpMessageHandler,
    ICredentials
{
    Dictionary<string, byte[]> blobs = [];
    Dictionary<string, List<Entry>> trees = [];
    Dictionary<string, string> treePerCommit = [];
    Dictionary<string, string> commitPerBranch = [];

    public List<string> Requests { get; } = [];
    public List<string> PullRequestBodies { get; } = [];
    public bool CanPush { get; set; } = true;
    public bool TruncateRecursiveTrees { get; set; }
    public bool Mergeable { get; set; } = true;

    /// <summary>
    /// The number of requests for the state of a new fork or pull request, that are done before GitHub has finished processing it in the background.
    /// </summary>
    public int RequestsUntilProcessed { get; set; }

    public HttpStatusCode UnprocessedForkStatus { get; set; } = HttpStatusCode.Conflict;
    public List<TimeSpan> Delays { get; } = [];

    record Entry(string Path, string Mode, string Type, string Sha);

    public void AddRepository(string name, string branch, Dictionary<string, string> files, string? submodule = null)
    {
        var tree = AddTree("", files, submodule);
        commitPerBranch[$"{name}/{branch}"] = AddCommit(tree);
    }

    public Dictionary<string, string> FilesInBranch(string name, string branch) =>
        FilesInCommit(commitPerBranch[$"{name}/{branch}"]);

    public Dictionary<string, string> FilesInCommit(string commit)
    {
        var files = new Dictionary<string, string>();
        AddFiles(treePerCommit[commit], "");
        return files;

        void AddFiles(string tree, string prefix)
        {
            foreach (var entry in trees[tree])
            {
                switch (entry.Type)
                {
                    case "tree":
                        AddFiles(entry.Sha, $"{prefix}{entry.Path}/");
                        break;
                    case "blob":
                        files[prefix + entry.Path] = Encoding.UTF8.GetString(blobs[entry.Sha]);
                        break;
                    default:
                        files[prefix + entry.Path] = $"{entry.Type} {entry.Sha}";
                        break;
                }
            }
        }
    }

    public int CountRequests(string start) =>
        Requests.Count(_ => _.StartsWith(start));

    public IGitProviderGateway CreateGateway(IWebProxy? webProxy, Action<string> log) =>
        new GitHubGateway(
            Octokit.Credentials.Anonymous,
            () => this,
            log,
            _ =>
            {
                Delays.Add(_);
                return Task.CompletedTask;
            });

    public LibGit2Sharp.Credentials CreateLibGit2SharpCredentials() =>
        new LibGit2Sharp.DefaultCredentials();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var uri = request.RequestUri!;
        Requests.Add($"{request.Method} {uri.PathAndQuery}");

        JsonNode? body = null;
        if (request.Content != null)
        {
            body = JsonNode.Parse(await request.Content.ReadAsStringAsync(cancel));
        }

        var (status, result) = Handle(request.Method.Method, uri, body);
        return new(status)
        {
            RequestMessage = request,
            Content = new StringContent(JsonSerializer.Serialize(result), Encoding.UTF8, "application/json")
        };
    }

    (HttpStatusCode, object) Handle(string method, Uri uri, JsonNode? body)
    {
        if (uri.AbsolutePath == "/user")
        {
            return Ok(new
            {
                login = "the-login"
            });
        }

        // repos/{owner}/{name}/{action}
        var segments = uri.AbsolutePath.Trim('/').Split('/', 4);
        var name = segments[2];
        var action = "";
        if (segments.Length == 4)
        {
            action = segments[3];
        }

        var id = action.Split('/').Last();

        switch (method, action)
        {
            case ("GET", ""):
                return Ok(new
                {
                    id = 1,
                    name,
                    permissions = new
                    {
                        pull = true,
                        push = CanPush
                    }
                });

            case ("POST", "forks"):
                return Ok(new
                {
                    id = 2,
                    name,
                    full_name = $"the-login/{name}",
                    default_branch = "main",
                    clone_url = "the-clone-url",
                    owner = new
                    {
                        login = "the-login",
                        location = "the-location"
                    }
                });

            case ("GET", "pulls"):
                return Ok(Array.Empty<object>());

            case ("POST", "pulls"):
                PullRequestBodies.Add((string) body!["body"]!);
                headOfPullRequest = $"{name}/{body["head"]}";
                baseOfPullRequest = $"{name}/{body["base"]}";
                isMergeableKnown = false;
                return Ok(PullRequest());

            case ("GET", "pulls/1"):
                isMergeableKnown = IsProcessed();
                return Ok(PullRequest());

            case ("PUT", "pulls/1/merge") when !isMergeableKnown || !Mergeable:
                return (HttpStatusCode.MethodNotAllowed, new
                {
                    message = "Pull Request is not mergeable"
                });

            case ("PUT", "pulls/1/merge"):
                commitPerBranch[baseOfPullRequest!] = commitPerBranch[headOfPullRequest!];
                return Ok(new
                {
                    merged = true
                });

            case ("GET", _) when action.StartsWith("git/ref") && segments[1] == "the-login":
                if (!IsProcessed())
                {
                    return (UnprocessedForkStatus, new
                    {
                        message = "Git Repository is empty."
                    });
                }

                return Ok(Reference("main", new('a', 40)));

            case ("GET", _) when action.StartsWith("git/ref"):
                var branch = action.Substring(action.IndexOf("heads/", StringComparison.Ordinal) + "heads/".Length);
                return Ok(Reference(branch, commitPerBranch[$"{name}/{branch}"]));

            case ("POST", "git/refs"):
                var newBranch = ((string) body!["ref"]!).Substring("refs/heads/".Length);
                var newCommit = (string) body["sha"]!;
                commitPerBranch.Add($"{name}/{newBranch}", newCommit);
                return Ok(Reference(newBranch, newCommit));

            case ("GET", _) when action.StartsWith("git/commits/"):
                return Ok(new
                {
                    sha = id,
                    tree = new
                    {
                        sha = treePerCommit[id]
                    }
                });

            case ("POST", "git/commits"):
                return Ok(new
                {
                    sha = AddCommit((string) body!["tree"]!)
                });

            case ("GET", _) when action.StartsWith("git/trees/"):
                return Ok(GetTree(id, uri.Query.Contains("recursive")));

            case ("POST", "git/trees"):
                return CreateTree(body!["tree"]!.AsArray());

            case ("GET", _) when action.StartsWith("git/blobs/"):
                return Ok(new
                {
                    sha = id,
                    encoding = "base64",
                    content = Convert.ToBase64String(blobs[id])
                });

            case ("POST", "git/blobs"):
                return Ok(new
                {
                    sha = AddBlob(Convert.FromBase64String((string) body!["content"]!))
                });

            default:
                return (HttpStatusCode.NotFound, new
                {
                    message = "Not Found"
                });
        }
    }

    string? headOfPullRequest;
    string? baseOfPullRequest;
    bool isMergeableKnown;

    object PullRequest()
    {
        bool? mergeable = null;
        if (isMergeableKnown)
        {
            mergeable = Mergeable;
        }

        return new
        {
            id = 1,
            number = 1,
            mergeable
        };
    }

    bool IsProcessed()
    {
        if (RequestsUntilProcessed == 0)
        {
            return true;
        }

        RequestsUntilProcessed--;
        return false;
    }

    static (HttpStatusCode, object) Ok(object result) =>
        (HttpStatusCode.OK, result);

    static object Reference(string branch, string commit) =>
        new
        {
            @ref = $"refs/heads/{branch}",
            @object = new
            {
                sha = commit,
                type = "commit"
            }
        };

    object GetTree(string sha, bool recursive)
    {
        var entries = trees[sha];
        if (recursive)
        {
            entries = Flatten(sha, "").ToList();
            if (TruncateRecursiveTrees)
            {
                entries = entries.Take(1).ToList();
            }
        }

        return new
        {
            sha,
            truncated = recursive && TruncateRecursiveTrees,
            tree = entries.Select(_ => new
            {
                path = _.Path,
                mode = _.Mode,
                type = _.Type,
                sha = _.Sha
            })
        };
    }

    IEnumerable<Entry> Flatten(string sha, string prefix)
    {
        foreach (var entry in trees[sha])
        {
            yield return entry with
            {
                Path = prefix + entry.Path
            };
            if (entry.Type != "tree")
            {
                continue;
            }

            foreach (var nested in Flatten(entry.Sha, $"{prefix}{entry.Path}/"))
            {
                yield return nested;
            }
        }
    }

    (HttpStatusCode, object) CreateTree(JsonArray items)
    {
        var entries = items
            .Select(_ => new Entry((string) _!["path"]!, (string) _["mode"]!, (string) _["type"]!, (string) _["sha"]!))
            .ToList();

        var isValid = entries.DistinctBy(_ => _.Path).Count() == entries.Count &&
                      entries.Where(_ => _.Type == "blob").All(_ => blobs.ContainsKey(_.Sha)) &&
                      entries.Where(_ => _.Type == "tree").All(_ => trees.ContainsKey(_.Sha));
        if (!isValid)
        {
            return (HttpStatusCode.UnprocessableEntity, new
            {
                message = "Invalid tree"
            });
        }

        return Ok(new
        {
            sha = AddTree(entries)
        });
    }

    string AddTree(string prefix, Dictionary<string, string> files, string? submodule)
    {
        var entries = new List<Entry>();
        foreach (var group in files
                     .Where(_ => _.Key.StartsWith(prefix))
                     .GroupBy(_ => _.Key.Substring(prefix.Length).Split('/')[0]))
        {
            var path = prefix + group.Key;
            if (files.TryGetValue(path, out var content))
            {
                entries.Add(new(group.Key, "100644", "blob", AddBlob(Encoding.UTF8.GetBytes(content))));
                continue;
            }

            entries.Add(new(group.Key, "040000", "tree", AddTree($"{path}/", files, null)));
        }

        if (submodule != null)
        {
            entries.Add(new(submodule, "160000", "commit", new('a', 40)));
        }

        return AddTree(entries);
    }

    string AddTree(List<Entry> entries)
    {
        using var stream = new MemoryStream();
        foreach (var entry in entries.OrderBy(SortKey, StringComparer.Ordinal))
        {
            stream.Write(Encoding.UTF8.GetBytes($"{entry.Mode.TrimStart('0')} {entry.Path}\0"));
            stream.Write(Convert.FromHexString(entry.Sha));
        }

        var sha = Sha("tree", stream.ToArray());
        trees[sha] = entries;
        return sha;
    }

    // Git sorts a folder as if its name ends with a slash
    static string SortKey(Entry entry)
    {
        if (entry.Type == "tree")
        {
            return $"{entry.Path}/";
        }

        return entry.Path;
    }

    string AddBlob(byte[] content)
    {
        var sha = Sha("blob", content);
        blobs[sha] = content;
        return sha;
    }

    string AddCommit(string tree)
    {
        var sha = Sha("commit", Encoding.UTF8.GetBytes($"{tree} {treePerCommit.Count}"));
        treePerCommit[sha] = tree;
        return sha;
    }

    static string Sha(string type, byte[] content)
    {
        var header = Encoding.UTF8.GetBytes($"{type} {content.Length}\0");
        return Convert.ToHexString(SHA1.HashData([.. header, .. content])).ToLowerInvariant();
    }
}
