// ---------------------------------------------------------
// Copyright (c) North East London ICB. All rights reserved.
// ---------------------------------------------------------

using System.Collections.Generic;
using System.IO;
using ADotNet.Clients;
using ADotNet.Models.Pipelines.GithubPipelines.DotNets;
using ADotNet.Models.Pipelines.GithubPipelines.DotNets.Tasks;
using ADotNet.Models.Pipelines.GithubPipelines.DotNets.Tasks.SetupDotNetTaskV5s;

namespace NHSDigital.ApiPlatform.Infrastructure.Services
{
    internal class ScriptGenerationService
    {
        private readonly ADotNetClient adotNetClient;

        public ScriptGenerationService() =>
            adotNetClient = new ADotNetClient();

        public void GenerateBuildScript(string branchName, string projectName, string dotNetVersion)
        {
            var githubPipeline = new GithubPipeline
            {
                Name = "Build",

                OnEvents = new Events
                {
                    Push = new PushEvent { Branches = [branchName] },

                    PullRequest = new PullRequestEvent
                    {
                        Types = ["opened", "synchronize", "reopened", "closed"]
                    }
                },

                Jobs = new Dictionary<string, Job>
                {
                    {
                        "build",
                        new Job
                        {
                            Name = "Build",
                            RunsOn = BuildMachines.UbuntuLatest,

                            Steps = new List<GithubTask>
                            {
                                new CheckoutTaskV5
                                {
                                    Name = "Check out"
                                },

                                new SetupDotNetTaskV5
                                {
                                    Name = "Setup .Net",

                                    With = new TargetDotNetVersionV5
                                    {
                                        DotNetVersion = dotNetVersion
                                    }
                                },

                                new RestoreTask
                                {
                                    Name = "Restore"
                                },

                                new DotNetBuildTask
                                {
                                    Name = "Build"
                                },

                                new TestTask
                                {
                                    Name = "Run Unit Tests",
                                    Shell = "pwsh",
                                    Run = CreateTestRunScript("*Tests.Unit*.csproj")
                                },

                                new TestTask
                                {
                                    Name = "Run Acceptance Tests",
                                    Shell = "pwsh",
                                    Run = CreateTestRunScript("*Tests.Acceptance*.csproj")
                                },

                                new TestTask
                                {
                                    Name = "Run Integration Tests",
                                    Shell = "pwsh",
                                    Run = CreateTestRunScript("*Tests.Integration*.csproj")
                                }
                            }
                        }
                    },
                    {
                        "add_tag",
                        new TagJobV3(
                            runsOn: BuildMachines.UbuntuLatest,
                            dependsOn: "build",
                            projectRelativePath: $"{projectName}/{projectName}.csproj",
                            branchName: branchName)
                        {
                            Name = "Tag and Release"
                        }
                    },
                    {
                        "publish",
                        new NugetTrustedPublishingJob(
                            runsOn: BuildMachines.UbuntuLatest,
                            dependsOn: "add_tag",
                            dotNetVersion: dotNetVersion,
                            nugetUser: "${{ secrets.NUGET_USER }}")
                        {
                            Name = "Publish to NuGet"
                        }
                    }
                }
            };

            string buildScriptPath = "../../../../.github/workflows/build.yml";
            string directoryPath = Path.GetDirectoryName(buildScriptPath);

            if (!Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }

            adotNetClient.SerializeAndWriteToFile(
                adoPipeline: githubPipeline,
                path: buildScriptPath);
        }

        public void GeneratePrLintScript(string branchName)
        {
            var githubPipeline = new GithubPipeline
            {
                Name = "PR Linter",

                OnEvents = new Events
                {
                    PullRequest = new PullRequestEvent
                    {
                        Types =
                        [
                            "opened",
                            "edited",
                            "synchronize",
                            "reopened",
                            "closed",
                            "labeled",
                            "unlabeled"
                        ],

                        Branches = [branchName]
                    }
                },

                Jobs = new Dictionary<string, Job>
                {
                    {
                        "label",
                        new LabelJobV3(runsOn: BuildMachines.UbuntuLatest)
                        {
                            Name = "Label"
                        }
                    },
                    {
                        "checkReleaseRequirements",
                        CreateCheckReleaseRequirementsJob(dependsOn: "label")
                    },
                    {
                        "requireIssueOrTask",
                        new RequireIssueOrTaskJobV2(excludedAuthors: "dependabot[bot]")
                        {
                            Name = "Require Issue Or Task Association",
                        }
                    },
                    {
                        "setAuthorAsPrAssignee",
                        new SetAuthorAsPrAssigneeJobV2(runsOn: BuildMachines.UbuntuLatest)
                        {
                            Name = "Set Author As PR Assignee",
                        }
                    },
                }
            };

            string buildScriptPath = "../../../../.github/workflows/prLinter.yml";
            string directoryPath = Path.GetDirectoryName(buildScriptPath);

            if (!Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }

            adotNetClient.SerializeAndWriteToFile(
                adoPipeline: githubPipeline,
                path: buildScriptPath);
        }

        private static Job CreateCheckReleaseRequirementsJob(string dependsOn)
        {
            return new Job
            {
                Name = "Check Release Requirements",
                RunsOn = BuildMachines.UbuntuLatest,
                Needs = [dependsOn],

                If =
                    "${{ !cancelled() && "
                        + "startsWith(github.event.pull_request.title, 'RELEASES:') }}",

                Steps = new List<GithubTask>
                {
                    new GithubTask
                    {
                        Name = "Check Release Title And Labels",
                        Uses = "actions/github-script@v8",

                        With = new Dictionary<string, string>
                        {
                            { "github-token", "${{ secrets.GITHUB_TOKEN }}" },
                            {
                                "script",
                                """
                                const pullRequest = context.payload.pull_request;

                                if (!pullRequest) {
                                  console.log('No pull request context available.');
                                  return;
                                }

                                const releasePrefix = 'RELEASES:';
                                const title = pullRequest.title;

                                if (!title.startsWith(releasePrefix)) {
                                  console.log(`PR title does not start with '${releasePrefix}'. Skipping release checks.`);
                                  return;
                                }

                                const errors = [];
                                const releaseTitlePattern = /^RELEASES:\s{1,2}v\d+\.\d+\.\d+(\.\d+)?$/;

                                if (!releaseTitlePattern.test(title)) {
                                  errors.push(
                                    `PR title '${title}' is invalid. '${releasePrefix}' must be followed by 1 or 2 ` +
                                    `whitespaces and then only a version in the format vX.Y.Z or vX.Y.Z.W ` +
                                    `(e.g. 'RELEASES: v1.2.3' or 'RELEASES: v1.2.4.5'). No other text is allowed.`);
                                }

                                const labels = await github.paginate(github.rest.issues.listLabelsOnIssue, {
                                  owner: context.repo.owner,
                                  repo: context.repo.repo,
                                  issue_number: pullRequest.number,
                                  per_page: 100
                                });

                                const labelNames = labels.map(label => label.name);
                                console.log(`PR labels: ${labelNames.join(', ') || '(none)'}`);

                                if (!labelNames.includes('RELEASES')) {
                                  errors.push(`A '${releasePrefix}' PR must be labelled with 'RELEASES'.`);
                                }

                                if (!labelNames.includes('PROVISION') && !labelNames.includes('CODE')) {
                                  errors.push(
                                    `A '${releasePrefix}' PR must be labelled with at least one of ` +
                                    `'PROVISION' or 'CODE' (both may be applied).`);
                                }

                                if (errors.length > 0) {
                                  errors.forEach(error => core.error(error));
                                  core.setFailed('PR does not meet the release requirements.');
                                  return;
                                }

                                console.log('PR meets the release requirements.');
                                """
                            }
                        }
                    }
                },

                Permissions = new Dictionary<string, string>
                {
                    { "contents", "read" },
                    { "issues", "read" },
                    { "pull-requests", "read" }
                }
            };
        }

        /// <summary>
        /// Runs every test project matching <paramref name="projectFilter"/> and fails the step if ANY of
        /// them failed. A bare loop reports only the last project's exit code, which silently hides a
        /// failure in every project but the last. An empty match is also a failure — it means the glob has
        /// drifted away from the projects it was meant to cover.
        /// </summary>
        private static string CreateTestRunScript(string projectFilter) =>
            $$"""
            $projects = Get-ChildItem -Path . -Filter "{{projectFilter}}" -Recurse
            if ($projects.Count -eq 0) {
              Write-Host "::error::No test projects matched {{projectFilter}}"
              exit 1
            }
            $failedProjects = @()
            foreach ($project in $projects) {
              Write-Host "Running tests for: $($project.FullName)"
              dotnet test --project $project.FullName --no-build --verbosity normal --ignore-exit-code 8
              if ($LASTEXITCODE -ne 0) { $failedProjects += $project.Name }
            }
            if ($failedProjects.Count -gt 0) {
              Write-Host "::error::Test failures in: $($failedProjects -join ', ')"
              exit 1
            }
            """;
    }
}
