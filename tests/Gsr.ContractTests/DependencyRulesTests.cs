using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace Gsr.ContractTests
{
    public sealed class DependencyRulesTests
    {
        private const string FormattedFixtureSource = "namespace Fixture\n{\n    public sealed class Sample\n    {\n        public int Value => 1;\n    }\n}\n";
        private const string UnformattedFixtureSource = "namespace Fixture\n{\npublic sealed class Sample{ public int Value=>1;}\n}\n";
        private const string InvalidFixtureSource = "namespace Fixture\n{\n    public sealed class Sample\n    {\n        public void Broken(\n    }\n}\n";
        private const string FixtureProjectXml = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <ImplicitUsings>enable</ImplicitUsings>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n";

        [Fact]
        public void Check_RepositoryGraph_ReturnsNoViolations()
        {
            var root = RepositoryRoot.Find();
            var graph = ProjectGraphLoader.Load(root);
            Assert.True(graph.Projects.Count > 0, $"No projects were discovered under repository root '{root}'.");

            var violations = DependencyRuleChecker.Check(graph);
            Assert.True(
                violations.Count == 0,
                "Repository dependency rule violations:" + Environment.NewLine + FormatViolations(violations));
        }

        [Fact]
        public void Check_ValidProjectGraph_ReturnsNoViolations()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Abstractions");
            repository.AddProject("Gsr.Events", "Gsr.Abstractions");
            repository.AddProject("Gsr.Time", "Gsr.Abstractions");
            repository.AddProject("Gsr.Scheduling", "Gsr.Abstractions", "Gsr.Time");
            repository.AddProject("Gsr.Runtime", "Gsr.Abstractions", "Gsr.Events", "Gsr.Time", "Gsr.Scheduling");
            repository.AddProject("Gsr.Domains.Combat", "Gsr.Abstractions", "Gsr.Events", "Gsr.Time");
            repository.AddProject("Gsr.Domains.Agriculture", "Gsr.Abstractions", "Gsr.Events");
            repository.AddProject("Gsr.Domains.CalendarWeather", "Gsr.Abstractions", "Gsr.Time", "Gsr.Events");
            repository.AddProject(
                "Gsr.Integrations.CombatAgriculture",
                "Gsr.Abstractions",
                "Gsr.Domains.Combat",
                "Gsr.Domains.Agriculture",
                "Gsr.Domains.CalendarWeather",
                "Gsr.Events");
            repository.AddProject(
                "Gsr.Host.Headless",
                "Gsr.Abstractions",
                "Gsr.Runtime",
                "Gsr.Events",
                "Gsr.Time",
                "Gsr.Scheduling",
                "Gsr.Domains.Combat",
                "Gsr.Domains.Agriculture",
                "Gsr.Domains.CalendarWeather",
                "Gsr.Integrations.CombatAgriculture");
            repository.AddProject("Gsr.Time.UnitTests", "Gsr.Time");
            repository.AddProject("Gsr.ContractTests", "Gsr.Abstractions");
            repository.AddProject("Gsr.IntegrationTests", "Gsr.Host.Headless", "Gsr.Domains.Combat");
            repository.AddProject("Gsr.DeterminismTests", "Gsr.Host.Headless", "Gsr.Integrations.CombatAgriculture");
            repository.AddProject("Gsr.PersistenceCompatibilityTests", "Gsr.Host.Headless");
            repository.AddProject("Gsr.Sample.HeadlessWorld", "Gsr.Host.Headless");
            repository.AddProject(
                "Gsr.Sample.FireToFertility",
                "Gsr.Host.Headless",
                "Gsr.Integrations.CombatAgriculture",
                "Gsr.Domains.Combat");
            repository.AddProject("Gsr.Benchmarks.Core", "Gsr.Runtime", "Gsr.Time");
            repository.AddProject("Gsr.Benchmarks.EndToEnd", "Gsr.Host.Headless", "Gsr.Sample.HeadlessWorld");

            var violations = repository.Check();
            Assert.True(violations.Count == 0, FormatViolations(violations));
        }

        [Fact]
        public void Check_AbstractionsReferencingProject_ReportsAbstractionsLeafViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Abstractions", "Gsr.Events");
            repository.AddProject("Gsr.Events");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.AbstractionsMustNotReferenceGsrProject, violation.RuleId);
        }

        [Theory]
        [InlineData("Gsr.Domains.Combat")]
        [InlineData("Gsr.Mods.Runtime")]
        [InlineData("Gsr.Rules.Runtime")]
        [InlineData("Gsr.Persistence.Json")]
        public void Check_RuntimeReferencingForbiddenProject_ReportsRuntimeForbiddenDependency(string forbiddenTarget)
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Runtime", forbiddenTarget);
            repository.AddProject(forbiddenTarget);

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.RuntimeForbiddenDependency, violation.RuleId);
        }

        [Fact]
        public void Check_RuntimeReferencingUnlistedCoreProject_ReportsDirectDependencyNotAllowed()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Runtime", "Gsr.Fields");
            repository.AddProject("Gsr.Fields");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionDirectDependencyNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_DomainReferencingAnotherDomain_ReportsDomainCrossReferenceViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Domains.Combat", "Gsr.Domains.Skills");
            repository.AddProject("Gsr.Domains.Skills");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.DomainCrossReference, violation.RuleId);
        }

        [Fact]
        public void Check_AgricultureReferencingRuntimeAndPersistenceAbstractions_ReturnsNoViolations()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Abstractions");
            repository.AddProject("Gsr.Events", "Gsr.Abstractions");
            repository.AddProject("Gsr.Fields", "Gsr.Abstractions");
            repository.AddProject("Gsr.Spatial.Abstractions", "Gsr.Abstractions");
            repository.AddProject("Gsr.Attributes", "Gsr.Abstractions", "Gsr.Events");
            repository.AddProject("Gsr.Relations", "Gsr.Abstractions");
            repository.AddProject("Gsr.Persistence.Abstractions", "Gsr.Abstractions");
            repository.AddProject("Gsr.Runtime", "Gsr.Abstractions", "Gsr.Events");
            repository.AddProject(
                "Gsr.Domains.Agriculture",
                "Gsr.Abstractions",
                "Gsr.Fields",
                "Gsr.Spatial.Abstractions",
                "Gsr.Attributes",
                "Gsr.Events",
                "Gsr.Relations",
                "Gsr.Runtime",
                "Gsr.Persistence.Abstractions");

            var violations = repository.Check();
            Assert.Empty(violations);
        }

        [Fact]
        public void Check_AgricultureReferencingCalendarWeather_ReportsDomainCrossReferenceViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Domains.CalendarWeather");
            repository.AddProject("Gsr.Domains.Agriculture", "Gsr.Domains.CalendarWeather");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.DomainCrossReference, violation.RuleId);
        }

        [Fact]
        public void Check_AgricultureReferencingUnlistedCoreProject_ReportsDirectDependencyNotAllowed()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time");
            repository.AddProject("Gsr.Domains.Agriculture", "Gsr.Time");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionDirectDependencyNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_OrganizationReferencingApprovedCoreProjects_ReturnsNoViolations()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Abstractions");
            repository.AddProject("Gsr.Relations", "Gsr.Abstractions");
            repository.AddProject("Gsr.Attributes", "Gsr.Abstractions", "Gsr.Events");
            repository.AddProject("Gsr.Events", "Gsr.Abstractions");
            repository.AddProject("Gsr.Rules.Abstractions", "Gsr.Abstractions");
            repository.AddProject("Gsr.Persistence.Abstractions", "Gsr.Abstractions");
            repository.AddProject("Gsr.Runtime", "Gsr.Abstractions", "Gsr.Events");
            repository.AddProject(
                "Gsr.Domains.Organization",
                "Gsr.Abstractions",
                "Gsr.Relations",
                "Gsr.Attributes",
                "Gsr.Rules.Abstractions",
                "Gsr.Events",
                "Gsr.Persistence.Abstractions",
                "Gsr.Runtime");

            var violations = repository.Check();
            Assert.Empty(violations);
        }

        [Fact]
        public void Check_OrganizationReferencingUnlistedCoreProject_ReportsDirectDependencyNotAllowed()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time");
            repository.AddProject("Gsr.Domains.Organization", "Gsr.Time");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionDirectDependencyNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_OrganizationReferencingAnotherDomain_ReportsDomainCrossReferenceViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Domains.Combat");
            repository.AddProject("Gsr.Domains.Organization", "Gsr.Domains.Combat");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.DomainCrossReference, violation.RuleId);
        }

        [Theory]
        [InlineData("Gsr.Time.UnitTests")]
        [InlineData("Gsr.Sample.HeadlessWorld")]
        [InlineData("Gsr.Benchmarks.Core")]
        public void Check_ProductionReferencingNonProductionProject_ReportsProductionLayerViolation(string targetProject)
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time", targetProject);
            repository.AddProject(targetProject);

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionCannotReferenceNonProduction, violation.RuleId);
        }

        [Fact]
        public void Check_ProductionReferencingHost_ReportsHostReverseReferenceViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time", "Gsr.Host.Headless");
            repository.AddProject("Gsr.Host.Headless");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionCannotReferenceHost, violation.RuleId);
        }

        [Fact]
        public void Check_ProductionReferencingUnlistedProject_ReportsDirectDependencyNotAllowed()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time", "Gsr.Fields");
            repository.AddProject("Gsr.Fields");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionDirectDependencyNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_SchedulingReferencingTime_ReturnsNoViolations()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Abstractions");
            repository.AddProject("Gsr.Time", "Gsr.Abstractions");
            repository.AddProject("Gsr.Scheduling", "Gsr.Abstractions", "Gsr.Time");

            var violations = repository.Check();
            Assert.Empty(violations);
        }

        [Fact]
        public void Check_SchedulingReferencingUnlistedProject_ReportsDirectDependencyNotAllowed()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Scheduling", "Gsr.Events");
            repository.AddProject("Gsr.Events");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ProductionDirectDependencyNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_CircularProjectReferences_ReportsCircularReferenceViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time", "Gsr.Scheduling");
            repository.AddProject("Gsr.Scheduling", "Gsr.Time");

            var cycleViolation = Assert.Single(
                repository.Check(),
                violation => violation.RuleId == DependencyRuleIds.CircularReference);
            Assert.Contains("Gsr.Time", cycleViolation.Message);
            Assert.Contains("Gsr.Scheduling", cycleViolation.Message);
        }

        [Fact]
        public void Check_UnitTestReferencingUnrelatedProject_ReportsUnitTestTargetViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time.UnitTests", "Gsr.Events");
            repository.AddProject("Gsr.Events");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.UnitTestTargetNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_ContractTestReferencingImplementation_ReportsContractTestTargetViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.ContractTests", "Gsr.Runtime");
            repository.AddProject("Gsr.Runtime");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.ContractTestTargetNotAllowed, violation.RuleId);
        }

        [Theory]
        [InlineData("Gsr.ContractTests")]
        [InlineData("Gsr.Sample.HeadlessWorld")]
        [InlineData("Gsr.Benchmarks.Core")]
        public void Check_TestReferencingNonProductionProject_ReportsTestLayerViolation(string targetProject)
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Time.UnitTests", targetProject);
            repository.AddProject(targetProject);

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.TestCannotReferenceNonProduction, violation.RuleId);
        }

        [Fact]
        public void Check_SampleReferencingPrivateCoreProject_ReportsSampleTargetViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Sample.HeadlessWorld", "Gsr.Runtime");
            repository.AddProject("Gsr.Runtime");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.SampleTargetNotAllowed, violation.RuleId);
        }

        [Fact]
        public void Check_BenchmarkReferencingTestProject_ReportsBenchmarkTargetViolation()
        {
            using var repository = new TemporaryRepository();
            repository.AddProject("Gsr.Benchmarks.Core", "Gsr.Time.UnitTests");
            repository.AddProject("Gsr.Time.UnitTests");

            var violation = Assert.Single(repository.Check());
            Assert.Equal(DependencyRuleIds.BenchmarkTargetNotAllowed, violation.RuleId);
        }

        [Fact]
        public void RunVerifyScript_FormattedFixture_ReturnsZero()
        {
            var result = RunVerifyFixture(FormattedFixtureSource);
            Assert.True(result.ExitCode == 0, $"verify.sh exited with {result.ExitCode}.{Environment.NewLine}{result.Output}");
            Assert.True(
                result.Output.Contains("[verify] all checks passed", StringComparison.Ordinal),
                $"verify.sh did not complete all stages.{Environment.NewLine}{result.Output}");
        }

        [Fact]
        public void RunVerifyScript_CompileErrorFixture_ReturnsNonZeroAtBuildStage()
        {
            var result = RunVerifyFixture(InvalidFixtureSource);
            Assert.True(result.ExitCode != 0, $"verify.sh unexpectedly succeeded.{Environment.NewLine}{result.Output}");
            Assert.True(
                result.Output.Contains("[verify] FAILED: build", StringComparison.Ordinal),
                $"verify.sh did not fail at the build stage.{Environment.NewLine}{result.Output}");
        }

        [Fact]
        public void RunVerifyScript_FormattingViolationFixture_ReturnsNonZeroAtFormatStage()
        {
            var result = RunVerifyFixture(UnformattedFixtureSource);
            Assert.True(result.ExitCode != 0, $"verify.sh unexpectedly succeeded.{Environment.NewLine}{result.Output}");
            Assert.True(
                result.Output.Contains("[verify] FAILED: format", StringComparison.Ordinal),
                $"verify.sh did not fail at the format stage.{Environment.NewLine}{result.Output}");
        }

        [Fact]
        public void CiWorkflow_Definition_ContainsPinnedSdkAndRequiredGates()
        {
            var workflow = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), ".github", "workflows", "ci.yml"));
            Assert.Contains("pull_request:", workflow);
            Assert.Contains("push:", workflow);
            Assert.Contains("10.0.405", workflow);
            Assert.Contains("dotnet restore Gsr.sln", workflow);
            Assert.Contains("dotnet build Gsr.sln -c Release --no-restore", workflow);
            Assert.Contains("dotnet test Gsr.sln -c Release --no-build --logger \"trx;LogFileName=test-results.trx\"", workflow);
            Assert.Contains("actions/upload-artifact", workflow);
            Assert.Contains("**/TestResults/*.trx", workflow);
            Assert.Contains("dotnet format Gsr.sln --verify-no-changes", workflow);
        }

        [Fact]
        public void CiWorkflow_Definition_DoesNotSuppressBuildOrTestFailures()
        {
            var workflow = File.ReadAllText(Path.Combine(RepositoryRoot.Find(), ".github", "workflows", "ci.yml"));
            Assert.DoesNotContain("continue-on-error", workflow);
            Assert.DoesNotContain("|| true", workflow);
        }

        private static string FormatViolations(IEnumerable<DependencyViolation> violations)
        {
            return string.Join(Environment.NewLine, violations.Select(violation => violation.ToString()));
        }

        private static ProcessResult RunVerifyFixture(string sourceCode)
        {
            var scriptPath = Path.Combine(RepositoryRoot.Find(), "eng", "verify.sh");
            using var workspace = new TemporaryWorkspace();
            var projectPath = workspace.CreateProject(FixtureProjectXml, sourceCode);
            return RunVerifyScript(scriptPath, projectPath);
        }

        private static ProcessResult RunVerifyScript(string scriptPath, string workspacePath)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = FindBash(),
                WorkingDirectory = Path.GetDirectoryName(workspacePath) ?? RepositoryRoot.Find(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(NormalizeShellPath(scriptPath));
            startInfo.ArgumentList.Add(NormalizeShellPath(workspacePath));
            startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            startInfo.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            startInfo.Environment["DOTNET_NOLOGO"] = "1";

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Failed to start shell '{startInfo.FileName}'.");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(240_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Process exited between the timeout check and termination.
                }

                throw new TimeoutException($"verify script timed out for workspace '{workspacePath}'.");
            }

            process.WaitForExit();
            var output = outputTask.GetAwaiter().GetResult();
            var error = errorTask.GetAwaiter().GetResult();
            var combined = string.IsNullOrEmpty(error)
                ? output
                : output + Environment.NewLine + error;
            return new ProcessResult(process.ExitCode, combined);
        }

        private static string NormalizeShellPath(string path)
        {
            return OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
        }

        private static string FindBash()
        {
            var configured = Environment.GetEnvironmentVariable("GSR_BASH");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured;
            }

            if (!OperatingSystem.IsWindows())
            {
                return "bash";
            }

            var candidates = new List<string>();
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
            {
                candidates.Add(Path.Combine(programFiles, "Git", "bin", "bash.exe"));
                candidates.Add(Path.Combine(programFiles, "Git", "usr", "bin", "bash.exe"));
            }

            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(programFilesX86))
            {
                candidates.Add(Path.Combine(programFilesX86, "Git", "bin", "bash.exe"));
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                candidates.Add(Path.Combine(localAppData, "Programs", "Git", "bin", "bash.exe"));
            }

            var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                candidates.Add(Path.Combine(directory.Trim().Trim('"'), "bash.exe"));
            }

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return "bash";
        }

        private sealed record ProcessResult(int ExitCode, string Output);
    }

    internal static class DependencyRuleIds
    {
        public const string DuplicateProjectName = "DuplicateProjectName";
        public const string ProjectOutsideKnownRoots = "ProjectOutsideKnownRoots";
        public const string UnresolvedReference = "UnresolvedReference";
        public const string AbstractionsMustNotReferenceGsrProject = "AbstractionsMustNotReferenceGsrProject";
        public const string RuntimeForbiddenDependency = "RuntimeForbiddenDependency";
        public const string DomainCrossReference = "DomainCrossReference";
        public const string ProductionCannotReferenceHost = "ProductionCannotReferenceHost";
        public const string ProductionCannotReferenceNonProduction = "ProductionCannotReferenceNonProduction";
        public const string ProductionDirectDependencyNotAllowed = "ProductionDirectDependencyNotAllowed";
        public const string TestCannotReferenceNonProduction = "TestCannotReferenceNonProduction";
        public const string UnitTestTargetNotAllowed = "UnitTestTargetNotAllowed";
        public const string ContractTestTargetNotAllowed = "ContractTestTargetNotAllowed";
        public const string UnclassifiedTestProject = "UnclassifiedTestProject";
        public const string SampleTargetNotAllowed = "SampleTargetNotAllowed";
        public const string BenchmarkTargetNotAllowed = "BenchmarkTargetNotAllowed";
        public const string CircularReference = "CircularReference";
    }

    internal enum ProjectCategory
    {
        Production,
        Test,
        Sample,
        Benchmark,
        Unknown,
    }

    internal sealed record ProjectReferenceRecord(string TargetName, string IncludePath, string? ResolvedFullPath);

    internal sealed record ProjectNode(
        string Name,
        string FullPath,
        string RelativePath,
        ProjectCategory Category,
        IReadOnlyList<ProjectReferenceRecord> References);

    internal sealed record ProjectGraph(string Root, IReadOnlyList<ProjectNode> Projects);

    internal sealed record DependencyViolation(string RuleId, string Source, string Target, string Message)
    {
        public override string ToString()
        {
            return $"{RuleId}: {Source} -> {Target}: {Message}";
        }
    }

    internal static class RepositoryRoot
    {
        public static string Find()
        {
            var configured = Environment.GetEnvironmentVariable("GSR_REPO_ROOT");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var configuredRoot = Path.GetFullPath(configured);
                if (File.Exists(Path.Combine(configuredRoot, "Gsr.sln")))
                {
                    return configuredRoot;
                }

                throw new InvalidOperationException($"GSR_REPO_ROOT does not contain Gsr.sln: '{configuredRoot}'.");
            }

            var starts = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
            foreach (var start in starts)
            {
                var current = new DirectoryInfo(start);
                while (current is not null)
                {
                    if (File.Exists(Path.Combine(current.FullName, "Gsr.sln")))
                    {
                        return current.FullName;
                    }

                    current = current.Parent;
                }
            }

            throw new InvalidOperationException(
                "Could not locate repository root (Gsr.sln) from AppContext.BaseDirectory or the current directory.");
        }
    }

    internal static class ProjectGraphLoader
    {
        private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin",
            "obj",
            ".git",
            "TestResults",
        };

        public static ProjectGraph Load(string root)
        {
            var fullRoot = Path.GetFullPath(root);
            if (!Directory.Exists(fullRoot))
            {
                throw new DirectoryNotFoundException($"Repository root does not exist: '{fullRoot}'.");
            }

            var projectFiles = Directory
                .EnumerateFiles(fullRoot, "*.csproj", SearchOption.AllDirectories)
                .Where(path => !IsExcluded(fullRoot, path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();

            var projects = new List<ProjectNode>(projectFiles.Count);
            foreach (var projectFile in projectFiles)
            {
                projects.Add(LoadProject(fullRoot, projectFile));
            }

            return new ProjectGraph(fullRoot, projects);
        }

        private static ProjectNode LoadProject(string root, string projectFile)
        {
            var projectDirectory = Path.GetDirectoryName(projectFile)
                ?? throw new InvalidDataException($"Project file has no directory: '{projectFile}'.");
            var references = new List<ProjectReferenceRecord>();

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };

            XDocument document;
            using (var stream = File.OpenRead(projectFile))
            using (var reader = XmlReader.Create(stream, settings))
            {
                try
                {
                    document = XDocument.Load(reader);
                }
                catch (XmlException exception)
                {
                    throw new InvalidDataException($"Project file is not valid XML: '{projectFile}'.", exception);
                }
            }

            foreach (var element in document.Descendants().Where(element => element.Name.LocalName == "ProjectReference"))
            {
                var include = element.Attribute("Include")?.Value;
                if (string.IsNullOrWhiteSpace(include))
                {
                    throw new InvalidDataException($"ProjectReference without Include attribute in '{projectFile}'.");
                }

                var normalizedInclude = include.Replace('\\', '/');
                var targetName = Path.GetFileNameWithoutExtension(normalizedInclude);
                var resolvedPath = Path.GetFullPath(Path.Combine(projectDirectory, normalizedInclude));
                var resolvedFullPath = File.Exists(resolvedPath) ? resolvedPath : null;
                references.Add(new ProjectReferenceRecord(targetName, include, resolvedFullPath));
            }

            var relativePath = Path.GetRelativePath(root, projectFile).Replace('\\', '/');
            var name = Path.GetFileNameWithoutExtension(projectFile);
            return new ProjectNode(name, projectFile, relativePath, Classify(relativePath), references);
        }

        private static bool IsExcluded(string root, string path)
        {
            var relative = Path.GetRelativePath(root, path);
            var segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            return segments.Any(segment => ExcludedDirectoryNames.Contains(segment));
        }

        private static ProjectCategory Classify(string relativePath)
        {
            var firstSeparator = relativePath.IndexOf('/');
            var firstSegment = firstSeparator < 0 ? relativePath : relativePath[..firstSeparator];
            return firstSegment switch
            {
                "src" => ProjectCategory.Production,
                "tests" => ProjectCategory.Test,
                "samples" => ProjectCategory.Sample,
                "benchmarks" => ProjectCategory.Benchmark,
                _ => ProjectCategory.Unknown,
            };
        }
    }

    internal static class DependencyRuleChecker
    {
        private static readonly IReadOnlyDictionary<string, HashSet<string>> ProductionWhitelist = CreateProductionWhitelist();

        public static IReadOnlyList<DependencyViolation> Check(ProjectGraph graph)
        {
            var violations = new List<DependencyViolation>();
            var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

            foreach (var duplicateGroup in graph.Projects
                .GroupBy(project => project.Name, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var paths = string.Join(
                    ", ",
                    duplicateGroup
                        .Select(project => project.RelativePath)
                        .OrderBy(path => path, StringComparer.Ordinal));
                violations.Add(new DependencyViolation(
                    DependencyRuleIds.DuplicateProjectName,
                    duplicateGroup.Key,
                    duplicateGroup.Key,
                    $"Multiple project files share the same project name: {paths}."));
            }

            foreach (var project in graph.Projects
                .Where(project => project.Category == ProjectCategory.Unknown)
                .OrderBy(project => project.RelativePath, StringComparer.Ordinal))
            {
                violations.Add(new DependencyViolation(
                    DependencyRuleIds.ProjectOutsideKnownRoots,
                    project.Name,
                    project.RelativePath,
                    "Project file is outside src/tests/samples/benchmarks."));
            }

            var projectsByPath = new Dictionary<string, ProjectNode>(pathComparer);
            foreach (var project in graph.Projects.OrderBy(project => project.FullPath, StringComparer.Ordinal))
            {
                projectsByPath.TryAdd(Path.GetFullPath(project.FullPath), project);
            }

            foreach (var source in graph.Projects.OrderBy(project => project.FullPath, StringComparer.Ordinal))
            {
                foreach (var reference in source.References.OrderBy(reference => reference.TargetName, StringComparer.Ordinal))
                {
                    CheckReference(source, reference, projectsByPath, violations);
                }
            }

            CheckCycles(graph, projectsByPath, pathComparer, violations);

            return violations
                .OrderBy(violation => violation.RuleId, StringComparer.Ordinal)
                .ThenBy(violation => violation.Source, StringComparer.Ordinal)
                .ThenBy(violation => violation.Target, StringComparer.Ordinal)
                .ThenBy(violation => violation.Message, StringComparer.Ordinal)
                .ToList();
        }

        private static void CheckReference(
            ProjectNode source,
            ProjectReferenceRecord reference,
            IReadOnlyDictionary<string, ProjectNode> projectsByPath,
            List<DependencyViolation> violations)
        {
            if (reference.ResolvedFullPath is null
                || !projectsByPath.TryGetValue(Path.GetFullPath(reference.ResolvedFullPath), out var target))
            {
                violations.Add(new DependencyViolation(
                    DependencyRuleIds.UnresolvedReference,
                    source.Name,
                    reference.TargetName,
                    $"Project reference '{reference.IncludePath}' does not resolve to a project inside the analyzed repository."));
                return;
            }

            if (source.Category == ProjectCategory.Unknown || target.Category == ProjectCategory.Unknown)
            {
                return;
            }

            switch (source.Category)
            {
                case ProjectCategory.Production:
                    CheckProductionReference(source, target, violations);
                    return;
                case ProjectCategory.Test:
                    CheckTestReference(source, target, violations);
                    return;
                case ProjectCategory.Sample:
                    CheckSampleReference(source, target, violations);
                    return;
                case ProjectCategory.Benchmark:
                    CheckBenchmarkReference(source, target, violations);
                    return;
            }
        }

        private static void CheckProductionReference(
            ProjectNode source,
            ProjectNode target,
            List<DependencyViolation> violations)
        {
            if (target.Category != ProjectCategory.Production)
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.ProductionCannotReferenceNonProduction,
                    source,
                    target,
                    "Production projects may only reference production projects.");
                return;
            }

            if (source.Name == "Gsr.Abstractions")
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.AbstractionsMustNotReferenceGsrProject,
                    source,
                    target,
                    "Gsr.Abstractions is the dependency root and may not reference any other GSR project.");
                return;
            }

            if (target.Name == "Gsr.Host.Headless")
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.ProductionCannotReferenceHost,
                    source,
                    target,
                    "Production projects may not reference Gsr.Host.Headless.");
                return;
            }

            if (source.Name == "Gsr.Runtime" && IsRuntimeForbiddenTarget(target.Name))
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.RuntimeForbiddenDependency,
                    source,
                    target,
                    "Gsr.Runtime may not reference Domains.*, Mods.*, Rules.Runtime or Persistence.Json.");
                return;
            }

            if (IsDomainProject(source.Name) && IsDomainProject(target.Name))
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.DomainCrossReference,
                    source,
                    target,
                    "Domain projects may not reference other domain projects directly; use an Integration project.");
                return;
            }

            if (source.Name == "Gsr.Host.Headless")
            {
                return;
            }

            if (!ProductionWhitelist.TryGetValue(source.Name, out var allowedTargets)
                || !allowedTargets.Contains(target.Name))
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.ProductionDirectDependencyNotAllowed,
                    source,
                    target,
                    "Direct project reference is not in the approved production dependency matrix.");
            }
        }

        private static void CheckTestReference(
            ProjectNode source,
            ProjectNode target,
            List<DependencyViolation> violations)
        {
            if (target.Category != ProjectCategory.Production)
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.TestCannotReferenceNonProduction,
                    source,
                    target,
                    "Test projects may only reference production projects.");
                return;
            }

            if (source.Name.EndsWith(".UnitTests", StringComparison.Ordinal))
            {
                if (!IsAllowedUnitTestTarget(source.Name, target.Name))
                {
                    AddViolation(
                        violations,
                        DependencyRuleIds.UnitTestTargetNotAllowed,
                        source,
                        target,
                        "Unit test projects may only reference the production projects they test.");
                }

                return;
            }

            if (source.Name == "Gsr.ContractTests")
            {
                if (!IsContractAssembly(target.Name))
                {
                    AddViolation(
                        violations,
                        DependencyRuleIds.ContractTestTargetNotAllowed,
                        source,
                        target,
                        "ContractTests may only reference public contract assemblies.");
                }

                return;
            }

            if (source.Name is "Gsr.IntegrationTests" or "Gsr.DeterminismTests" or "Gsr.PersistenceCompatibilityTests")
            {
                return;
            }

            AddViolation(
                violations,
                DependencyRuleIds.UnclassifiedTestProject,
                source,
                target,
                "Test project does not match a recognized test suite policy.");
        }

        private static void CheckSampleReference(
            ProjectNode source,
            ProjectNode target,
            List<DependencyViolation> violations)
        {
            var isAllowed = target.Category == ProjectCategory.Production
                && (target.Name == "Gsr.Host.Headless"
                    || target.Name.StartsWith("Gsr.Domains.", StringComparison.Ordinal)
                    || target.Name.StartsWith("Gsr.Integrations.", StringComparison.Ordinal));
            if (!isAllowed)
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.SampleTargetNotAllowed,
                    source,
                    target,
                    "Samples may only reference Host and public Domain/Integration projects.");
            }
        }

        private static void CheckBenchmarkReference(
            ProjectNode source,
            ProjectNode target,
            List<DependencyViolation> violations)
        {
            var isAllowed = target.Category is ProjectCategory.Production or ProjectCategory.Sample;
            if (!isAllowed)
            {
                AddViolation(
                    violations,
                    DependencyRuleIds.BenchmarkTargetNotAllowed,
                    source,
                    target,
                    "Benchmarks may only reference production projects or samples.");
            }
        }

        private static void CheckCycles(
            ProjectGraph graph,
            IReadOnlyDictionary<string, ProjectNode> projectsByPath,
            StringComparer pathComparer,
            List<DependencyViolation> violations)
        {
            var states = new Dictionary<string, VisitState>(pathComparer);
            var stack = new List<ProjectNode>();
            var reportedCycles = new HashSet<string>(StringComparer.Ordinal);

            void Visit(ProjectNode project)
            {
                var key = Path.GetFullPath(project.FullPath);
                states[key] = VisitState.Visiting;
                stack.Add(project);

                foreach (var reference in project.References.OrderBy(reference => reference.TargetName, StringComparer.Ordinal))
                {
                    if (reference.ResolvedFullPath is null
                        || !projectsByPath.TryGetValue(Path.GetFullPath(reference.ResolvedFullPath), out var target))
                    {
                        continue;
                    }

                    var targetKey = Path.GetFullPath(target.FullPath);
                    var targetState = states.TryGetValue(targetKey, out var state) ? state : VisitState.Unvisited;
                    if (targetState == VisitState.Visiting)
                    {
                        var cycleStart = stack.FindIndex(
                            item => pathComparer.Equals(Path.GetFullPath(item.FullPath), targetKey));
                        if (cycleStart >= 0)
                        {
                            var cycleNodes = stack
                                .Skip(cycleStart)
                                .Select(item => item.Name)
                                .Append(target.Name)
                                .ToList();
                            var canonical = string.Join(
                                "|",
                                cycleNodes
                                    .Take(cycleNodes.Count - 1)
                                    .OrderBy(name => name, StringComparer.Ordinal));
                            if (reportedCycles.Add(canonical))
                            {
                                violations.Add(new DependencyViolation(
                                    DependencyRuleIds.CircularReference,
                                    cycleNodes[0],
                                    cycleNodes[^1],
                                    "Circular project reference: " + string.Join(" -> ", cycleNodes) + "."));
                            }
                        }
                    }
                    else if (targetState == VisitState.Unvisited)
                    {
                        Visit(target);
                    }
                }

                stack.RemoveAt(stack.Count - 1);
                states[key] = VisitState.Visited;
            }

            foreach (var project in graph.Projects.OrderBy(project => project.FullPath, StringComparer.Ordinal))
            {
                var key = Path.GetFullPath(project.FullPath);
                var state = states.TryGetValue(key, out var existing) ? existing : VisitState.Unvisited;
                if (state == VisitState.Unvisited)
                {
                    Visit(project);
                }
            }
        }

        private static void AddViolation(
            List<DependencyViolation> violations,
            string ruleId,
            ProjectNode source,
            ProjectNode target,
            string message)
        {
            violations.Add(new DependencyViolation(ruleId, source.Name, target.Name, message));
        }

        private static bool IsRuntimeForbiddenTarget(string projectName)
        {
            return projectName.StartsWith("Gsr.Domains.", StringComparison.Ordinal)
                || projectName.StartsWith("Gsr.Mods.", StringComparison.Ordinal)
                || projectName is "Gsr.Rules.Runtime" or "Gsr.Persistence.Json";
        }

        private static bool IsDomainProject(string projectName)
        {
            return projectName.StartsWith("Gsr.Domains.", StringComparison.Ordinal);
        }

        private static bool IsAllowedUnitTestTarget(string testProjectName, string targetProjectName)
        {
            const string prefix = "Gsr.";
            const string suffix = ".UnitTests";
            if (!testProjectName.StartsWith(prefix, StringComparison.Ordinal)
                || !testProjectName.EndsWith(suffix, StringComparison.Ordinal))
            {
                return false;
            }

            var area = testProjectName[prefix.Length..^suffix.Length];
            if (area.Length == 0)
            {
                return false;
            }

            return targetProjectName == $"Gsr.{area}"
                || targetProjectName.StartsWith($"Gsr.{area}.", StringComparison.Ordinal)
                || targetProjectName == $"Gsr.Domains.{area}"
                || targetProjectName.StartsWith($"Gsr.Domains.{area}.", StringComparison.Ordinal);
        }

        private static bool IsContractAssembly(string projectName)
        {
            return projectName == "Gsr.Abstractions"
                || projectName.EndsWith(".Abstractions", StringComparison.Ordinal);
        }

        private static IReadOnlyDictionary<string, HashSet<string>> CreateProductionWhitelist()
        {
            return new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
            {
                ["Gsr.Abstractions"] = Allowed(),
                ["Gsr.Runtime"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Storage.Abstractions",
                    "Gsr.Scheduling",
                    "Gsr.Events",
                    "Gsr.Time",
                    "Gsr.Diagnostics.Abstractions"),
                ["Gsr.Storage.Abstractions"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Storage.Soa"] = Allowed("Gsr.Storage.Abstractions", "Gsr.Abstractions"),
                ["Gsr.Storage.EcsAdapter"] = Allowed("Gsr.Storage.Abstractions", "Gsr.Abstractions"),
                ["Gsr.Time"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Scheduling"] = Allowed("Gsr.Abstractions", "Gsr.Time"),
                ["Gsr.Events"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Rules.Abstractions"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Rules.Runtime"] = Allowed(
                    "Gsr.Rules.Abstractions",
                    "Gsr.Abstractions",
                    "Gsr.Events",
                    "Gsr.Time",
                    "Gsr.Attributes",
                    "Gsr.Runtime"),
                ["Gsr.Attributes"] = Allowed("Gsr.Abstractions", "Gsr.Events"),
                ["Gsr.Relations"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Spatial.Abstractions"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Spatial.Grid"] = Allowed("Gsr.Spatial.Abstractions", "Gsr.Abstractions"),
                ["Gsr.Fields"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Persistence.Abstractions"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Persistence.Json"] = Allowed("Gsr.Persistence.Abstractions", "Gsr.Abstractions", "Gsr.Runtime"),
                ["Gsr.Diagnostics.Abstractions"] = Allowed("Gsr.Abstractions"),
                ["Gsr.Diagnostics.Runtime"] = Allowed(
                    "Gsr.Diagnostics.Abstractions",
                    "Gsr.Abstractions",
                    "Gsr.Events",
                    "Gsr.Scheduling"),
                ["Gsr.Mods.Abstractions"] = Allowed("Gsr.Abstractions", "Gsr.Rules.Abstractions"),
                ["Gsr.Mods.Runtime"] = Allowed(
                    "Gsr.Mods.Abstractions",
                    "Gsr.Rules.Abstractions",
                    "Gsr.Rules.Runtime",
                    "Gsr.Runtime",
                    "Gsr.Events"),
                ["Gsr.Mods.Dsl"] = Allowed("Gsr.Mods.Abstractions", "Gsr.Rules.Abstractions"),
                ["Gsr.Domains.Combat"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Events",
                    "Gsr.Attributes",
                    "Gsr.Time",
                    "Gsr.Spatial.Abstractions"),
                ["Gsr.Domains.StatusEffects"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Attributes",
                    "Gsr.Time",
                    "Gsr.Events"),
                ["Gsr.Domains.Skills"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Events",
                    "Gsr.Time",
                    "Gsr.Attributes"),
                ["Gsr.Domains.Projectiles"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Storage.Abstractions",
                    "Gsr.Spatial.Abstractions",
                    "Gsr.Time",
                    "Gsr.Events"),
                ["Gsr.Domains.Economy"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Events",
                    "Gsr.Persistence.Abstractions"),
                ["Gsr.Domains.CalendarWeather"] = Allowed("Gsr.Abstractions", "Gsr.Time", "Gsr.Events"),
                ["Gsr.Domains.Agriculture"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Fields",
                    "Gsr.Spatial.Abstractions",
                    "Gsr.Attributes",
                    "Gsr.Events",
                    "Gsr.Relations",
                    "Gsr.Runtime",
                    "Gsr.Persistence.Abstractions"),
                ["Gsr.Domains.Organization"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Relations",
                    "Gsr.Attributes",
                    "Gsr.Rules.Abstractions",
                    "Gsr.Events",
                    "Gsr.Persistence.Abstractions",
                    "Gsr.Runtime"),
                ["Gsr.Integrations.CombatAgriculture"] = Allowed(
                    "Gsr.Abstractions",
                    "Gsr.Domains.Combat",
                    "Gsr.Domains.Agriculture",
                    "Gsr.Domains.CalendarWeather",
                    "Gsr.Events",
                    "Gsr.Spatial.Abstractions",
                    "Gsr.Rules.Abstractions"),
            };
        }

        private static HashSet<string> Allowed(params string[] projectNames)
        {
            return new HashSet<string>(projectNames, StringComparer.Ordinal);
        }

        private enum VisitState
        {
            Unvisited,
            Visiting,
            Visited,
        }
    }

    internal sealed class TemporaryRepository : IDisposable
    {
        private readonly string _root;

        public TemporaryRepository()
        {
            _root = Path.Combine(Path.GetTempPath(), "gsr-dependency-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void AddProject(string projectName, params string[] referenceProjectNames)
        {
            var relativeProjectPath = PathForProjectName(projectName);
            var projectPath = Path.Combine(_root, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar));
            var projectDirectory = Path.GetDirectoryName(projectPath)
                ?? throw new InvalidOperationException($"Project path has no directory: '{projectPath}'.");
            Directory.CreateDirectory(projectDirectory);

            var referenceElements = new List<XElement>();
            foreach (var referenceProjectName in referenceProjectNames)
            {
                var targetRelativePath = PathForProjectName(referenceProjectName);
                var targetFullPath = Path.Combine(_root, targetRelativePath.Replace('/', Path.DirectorySeparatorChar));
                var include = Path.GetRelativePath(projectDirectory, targetFullPath).Replace('\\', '/');
                referenceElements.Add(new XElement("ProjectReference", new XAttribute("Include", include)));
            }

            var document = new XDocument(
                new XElement(
                    "Project",
                    new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                    new XElement("PropertyGroup", new XElement("TargetFramework", "net10.0")),
                    new XElement("ItemGroup", referenceElements)));
            document.Save(projectPath);
        }

        public IReadOnlyList<DependencyViolation> Check()
        {
            var graph = ProjectGraphLoader.Load(_root);
            return DependencyRuleChecker.Check(graph);
        }

        public void Dispose()
        {
            TemporaryDirectoryCleanup.Delete(_root);
        }

        private static string PathForProjectName(string projectName)
        {
            if (projectName.StartsWith("Gsr.Sample.", StringComparison.Ordinal))
            {
                return $"samples/{projectName}/{projectName}.csproj";
            }

            if (projectName.StartsWith("Gsr.Benchmarks.", StringComparison.Ordinal))
            {
                return $"benchmarks/{projectName}/{projectName}.csproj";
            }

            if (projectName.EndsWith("Tests", StringComparison.Ordinal))
            {
                return $"tests/{projectName}/{projectName}.csproj";
            }

            return $"src/{projectName}/{projectName}.csproj";
        }
    }

    internal sealed class TemporaryWorkspace : IDisposable
    {
        public TemporaryWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "gsr-verify-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string CreateProject(string projectXml, string sourceCode)
        {
            var projectPath = Path.Combine(Root, "Fixture.csproj");
            File.WriteAllText(projectPath, projectXml);
            File.WriteAllText(Path.Combine(Root, "Fixture.cs"), sourceCode);
            return projectPath;
        }

        public void Dispose()
        {
            TemporaryDirectoryCleanup.Delete(Root);
        }
    }

    internal static class TemporaryDirectoryCleanup
    {
        public static void Delete(string path)
        {
            for (var attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: true);
                    }

                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(100);
                }
                catch (UnauthorizedAccessException) when (attempt < 5)
                {
                    Thread.Sleep(100);
                }
            }
        }
    }
}
