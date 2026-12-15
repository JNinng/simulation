using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;

namespace Gsr.Mods.Runtime;

/// <summary>One resolved mod entry in activation order with its immutable host capability decisions.</summary>
public sealed record ResolvedMod(
    ModManifest Manifest,
    ModPackage? Package,
    IReadOnlyList<CapabilityGrant> CapabilityGrants)
{
    private readonly IReadOnlyList<CapabilityGrant>? _capabilityGrants =
        ModRuntimeCopy.ReadOnlyList(CapabilityGrants);

    public IReadOnlyList<CapabilityGrant> CapabilityGrants
    {
        get => _capabilityGrants!;
        init => _capabilityGrants = ModRuntimeCopy.ReadOnlyList(value);
    }

    public bool Equals(ResolvedMod? other)
    {
        return other is not null &&
            Equals(Manifest, other.Manifest) &&
            Equals(Package, other.Package) &&
            ModRuntimeCopy.ListEquals(_capabilityGrants, other._capabilityGrants);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Manifest);
        hash.Add(Package);
        hash.Add(ModRuntimeCopy.ListHashCode(_capabilityGrants));
        return hash.ToHashCode();
    }
}

/// <summary>Deterministic resolved plan: topological order with dependencies before dependents and a stable hash.</summary>
public sealed record ResolvedModPlan(IReadOnlyList<ResolvedMod> Mods, string PlanHash)
{
    private readonly IReadOnlyList<ResolvedMod>? _mods = ModRuntimeCopy.ReadOnlyList(Mods);

    public IReadOnlyList<ResolvedMod> Mods
    {
        get => _mods!;
        init => _mods = ModRuntimeCopy.ReadOnlyList(value);
    }

    public bool Equals(ResolvedModPlan? other)
    {
        return other is not null &&
            ModRuntimeCopy.ListEquals(_mods, other._mods) &&
            string.Equals(PlanHash, other.PlanHash, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ModRuntimeCopy.ListHashCode(_mods));
        hash.Add(PlanHash, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Resolution outcome. On failure <see cref="Plan"/> is null and <see cref="Diagnostics"/> is complete and sorted.
/// On success <see cref="Plan"/> is non-null; diagnostics can only contain non-blocking optional dependency notes.
/// </summary>
public sealed record ModResolutionResult(
    ResolvedModPlan? Plan,
    IReadOnlyList<ModValidationDiagnostic> Diagnostics)
{
    private readonly IReadOnlyList<ModValidationDiagnostic>? _diagnostics =
        ModRuntimeDiagnosticOrder.Normalize(Diagnostics);

    public IReadOnlyList<ModValidationDiagnostic> Diagnostics
    {
        get => _diagnostics!;
        init => _diagnostics = ModRuntimeDiagnosticOrder.Normalize(value);
    }

    public bool IsSuccess => Plan is not null;

    public bool Equals(ModResolutionResult? other)
    {
        return other is not null &&
            Equals(Plan, other.Plan) &&
            ModRuntimeCopy.ListEquals(_diagnostics, other._diagnostics);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Plan);
        hash.Add(ModRuntimeCopy.ListHashCode(_diagnostics));
        return hash.ToHashCode();
    }
}

/// <summary>
/// Pure mod dependency resolver. Validates manifests/packages against the host API version and capability
/// policy, selects at most one compatible version per mod id, resolves semantic version ranges, rejects cycles
/// and schema/namespace conflicts, and produces a deterministic topological plan. It never executes content.
/// </summary>
public sealed class DependencyResolver
{
    public ModResolutionResult Resolve(
        IReadOnlyList<ModPackage> packages,
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy capabilityPolicy)
    {
        if (packages is null)
        {
            return Failure(ModDiagnosticCodes.InvalidInput, "Mod package list is null.", null);
        }

        List<Candidate> candidates = new();
        List<ModValidationDiagnostic> diagnostics = new();
        for (int index = 0; index < packages.Count; index++)
        {
            ModPackage? package = packages[index];
            ModValidationResult validation = ModPackageValidator.ValidatePackage(
                package,
                hostApiVersion,
                capabilityPolicy);
            diagnostics.AddRange(validation.Diagnostics);
            if (package is null || !validation.IsValid)
            {
                continue;
            }

            Candidate? candidate = CreateCandidate(
                package.Manifest,
                validation.CapabilityGrants,
                package,
                diagnostics);
            if (candidate is not null)
            {
                candidates.Add(candidate);
            }
        }

        return ResolveCandidates(candidates, diagnostics, hostApiVersion, capabilityPolicy);
    }

    public ModResolutionResult Resolve(
        IReadOnlyList<ModManifest> manifests,
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy capabilityPolicy)
    {
        if (manifests is null)
        {
            return Failure(ModDiagnosticCodes.InvalidInput, "Mod manifest list is null.", null);
        }

        List<Candidate> candidates = new();
        List<ModValidationDiagnostic> diagnostics = new();
        for (int index = 0; index < manifests.Count; index++)
        {
            ModManifest? manifest = manifests[index];
            ModValidationResult validation = ModPackageValidator.ValidateManifest(
                manifest,
                hostApiVersion,
                capabilityPolicy);
            diagnostics.AddRange(validation.Diagnostics);
            if (manifest is null || !validation.IsValid)
            {
                continue;
            }

            Candidate? candidate = CreateCandidate(
                manifest,
                validation.CapabilityGrants,
                package: null,
                diagnostics);
            if (candidate is not null)
            {
                candidates.Add(candidate);
            }
        }

        return ResolveCandidates(candidates, diagnostics, hostApiVersion, capabilityPolicy);
    }

    private static ModResolutionResult ResolveCandidates(
        List<Candidate> candidates,
        List<ModValidationDiagnostic> diagnostics,
        ModSemanticVersion hostApiVersion,
        ModHostCapabilityPolicy capabilityPolicy)
    {
        if (diagnostics.Count == 0)
        {
            CheckDuplicateIdentities(candidates, diagnostics);
        }

        if (diagnostics.Count > 0)
        {
            return new ModResolutionResult(null, diagnostics);
        }

        if (candidates.Count == 0)
        {
            ModValidationResult hostResult = ModPackageValidator.ValidateHost(hostApiVersion, capabilityPolicy);
            if (!hostResult.IsValid)
            {
                return new ModResolutionResult(null, hostResult.Diagnostics);
            }

            ResolvedModPlan emptyPlan = BuildPlan(Array.Empty<Candidate>(), hostApiVersion);
            return new ModResolutionResult(emptyPlan, Array.Empty<ModValidationDiagnostic>());
        }

        Dictionary<string, List<Candidate>> candidatesByModId = new(StringComparer.Ordinal);
        for (int index = 0; index < candidates.Count; index++)
        {
            Candidate candidate = candidates[index];
            if (!candidatesByModId.TryGetValue(candidate.ModId, out List<Candidate>? group))
            {
                group = new List<Candidate>();
                candidatesByModId.Add(candidate.ModId, group);
            }

            group.Add(candidate);
        }

        List<string> modIds = new(candidatesByModId.Keys);
        modIds.Sort(StringComparer.Ordinal);
        for (int index = 0; index < modIds.Count; index++)
        {
            candidatesByModId[modIds[index]].Sort(CompareCandidatesDescending);
        }

        ResolutionSolver solver = new(candidatesByModId, modIds);
        if (!solver.Solve())
        {
            List<ModValidationDiagnostic> failures = new(solver.FailureDiagnostics);
            CollectMissingDependencyDiagnostics(candidatesByModId, modIds, failures);
            if (failures.Count == 0)
            {
                failures.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.ResolutionFailed,
                    "No compatible mod version assignment exists.",
                    null));
            }

            return new ModResolutionResult(null, failures);
        }

        Dictionary<string, Candidate> selected = solver.Assignment;
        List<ModValidationDiagnostic> cycleDiagnostics = DetectCycles(selected);
        if (cycleDiagnostics.Count > 0)
        {
            return new ModResolutionResult(null, cycleDiagnostics);
        }

        List<Candidate> ordered = TopologicalOrder(selected);
        if (ordered.Count != selected.Count)
        {
            return Failure(
                ModDiagnosticCodes.ResolutionFailed,
                "Mod dependency graph could not be ordered after cycle validation.",
                null);
        }

        HashSet<string> selectedModIds = new(selected.Keys, StringComparer.Ordinal);
        List<ModValidationDiagnostic> successDiagnostics = new();
        for (int index = 0; index < ordered.Count; index++)
        {
            Candidate candidate = ordered[index];
            for (int dependencyIndex = 0; dependencyIndex < candidate.Dependencies.Count; dependencyIndex++)
            {
                DependencyConstraint dependency = candidate.Dependencies[dependencyIndex];
                if (dependency.Optional && !selectedModIds.Contains(dependency.ModId))
                {
                    successDiagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.OptionalDependencyMissing,
                        FormattableString.Invariant(
                            $"Mod '{candidate.ModId}' optional dependency '{dependency.ModId}' ({dependency.Range.CanonicalText}) is not present; skipping."),
                        candidate.ModId));
                }
            }
        }

        ResolvedModPlan plan = BuildPlan(ordered, hostApiVersion);
        return new ModResolutionResult(plan, successDiagnostics);
    }

    private static void CollectMissingDependencyDiagnostics(
        IReadOnlyDictionary<string, List<Candidate>> candidatesByModId,
        IReadOnlyList<string> modIds,
        List<ModValidationDiagnostic> failures)
    {
        for (int modIndex = 0; modIndex < modIds.Count; modIndex++)
        {
            List<Candidate> candidates = candidatesByModId[modIds[modIndex]];
            for (int candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
            {
                Candidate candidate = candidates[candidateIndex];
                for (int dependencyIndex = 0; dependencyIndex < candidate.Dependencies.Count; dependencyIndex++)
                {
                    DependencyConstraint dependency = candidate.Dependencies[dependencyIndex];
                    if (!dependency.Optional &&
                        !string.Equals(dependency.ModId, candidate.ModId, StringComparison.Ordinal) &&
                        !candidatesByModId.ContainsKey(dependency.ModId))
                    {
                        failures.Add(CreateMissingDependencyDiagnostic(candidate, dependency));
                    }
                }
            }
        }
    }

    private static ModValidationDiagnostic CreateMissingDependencyDiagnostic(
        Candidate candidate,
        DependencyConstraint dependency)
    {
        return new ModValidationDiagnostic(
            ModDiagnosticCodes.MissingDependency,
            FormattableString.Invariant(
                $"Mod '{candidate.ModId}' requires missing dependency '{dependency.ModId}' in range '{dependency.Range.CanonicalText}'."),
            candidate.ModId);
    }

    private static Candidate? CreateCandidate(
        ModManifest manifest,
        IReadOnlyList<CapabilityGrant> grants,
        ModPackage? package,
        List<ModValidationDiagnostic> diagnostics)
    {
        if (manifest is null)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidManifest,
                "Mod manifest is null.",
                null));
            return null;
        }

        Result<ModSemanticVersion> versionResult = ModSemanticVersion.Parse(manifest.Version);
        if (!versionResult.IsSuccess)
        {
            diagnostics.Add(new ModValidationDiagnostic(
                ModDiagnosticCodes.InvalidVersion,
                FormattableString.Invariant(
                    $"Mod '{manifest.ModId ?? "<null>"}' has invalid version '{manifest.Version ?? "<null>"}'."),
                string.IsNullOrWhiteSpace(manifest.ModId) ? null : manifest.ModId));
            return null;
        }

        List<DependencyConstraint> dependencies = new();
        if (manifest.Dependencies is not null)
        {
            for (int index = 0; index < manifest.Dependencies.Count; index++)
            {
                ModDependency? dependency = manifest.Dependencies[index];
                if (dependency is null || string.IsNullOrWhiteSpace(dependency.ModId))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidDependency,
                        FormattableString.Invariant(
                            $"Mod '{manifest.ModId ?? "<null>"}' has an invalid dependency at index {index}."),
                        string.IsNullOrWhiteSpace(manifest.ModId) ? null : manifest.ModId));
                    return null;
                }

                Result<ModVersionRange> rangeResult = ModVersionRange.Parse(dependency.VersionRange);
                if (!rangeResult.IsSuccess)
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.InvalidVersionRange,
                        FormattableString.Invariant(
                            $"Mod '{manifest.ModId}' dependency '{dependency.ModId}' has invalid version range '{dependency.VersionRange ?? "<null>"}'."),
                        manifest.ModId));
                    return null;
                }

                dependencies.Add(new DependencyConstraint(
                    dependency.ModId,
                    rangeResult.Value,
                    dependency.Optional));
            }
        }

        return new Candidate(manifest, manifest.ModId, versionResult.Value, dependencies, grants, package);
    }

    private static void CheckDuplicateIdentities(
        List<Candidate> candidates,
        List<ModValidationDiagnostic> diagnostics)
    {
        List<Candidate> sorted = new(candidates);
        sorted.Sort(static (left, right) =>
        {
            int comparison = string.CompareOrdinal(left.ModId, right.ModId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Version.ToString(), right.Version.ToString());
            return comparison != 0
                ? comparison
                : string.CompareOrdinal(left.Manifest.ContentHash, right.Manifest.ContentHash);
        });

        Dictionary<PackageIdentityKey, bool> seen = new();
        for (int index = 0; index < sorted.Count; index++)
        {
            Candidate candidate = sorted[index];
            PackageIdentityKey key = new(candidate.ModId, candidate.Version.ToString());
            if (!seen.TryAdd(key, true))
            {
                diagnostics.Add(new ModValidationDiagnostic(
                    ModDiagnosticCodes.NamespaceConflict,
                    FormattableString.Invariant(
                        $"Mod namespace '{candidate.ModId}' version '{candidate.Version}' is declared by multiple packages."),
                    candidate.ModId));
            }
        }
    }

    private static int CompareCandidatesDescending(Candidate left, Candidate right)
    {
        int comparison = right.Version.CompareTo(left.Version);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(right.Version.ToString(), left.Version.ToString());
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(
            right.Manifest.ContentHash ?? string.Empty,
            left.Manifest.ContentHash ?? string.Empty);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(right.ModId, left.ModId);
    }

    private static List<ModValidationDiagnostic> DetectCycles(Dictionary<string, Candidate> selected)
    {
        List<string> modIds = new(selected.Keys);
        modIds.Sort(StringComparer.Ordinal);

        Dictionary<string, List<string>> adjacency = new(StringComparer.Ordinal);
        for (int index = 0; index < modIds.Count; index++)
        {
            string modId = modIds[index];
            Candidate candidate = selected[modId];
            SortedSet<string> neighbors = new(StringComparer.Ordinal);
            for (int dependencyIndex = 0; dependencyIndex < candidate.Dependencies.Count; dependencyIndex++)
            {
                string target = candidate.Dependencies[dependencyIndex].ModId;
                if (!string.Equals(target, modId, StringComparison.Ordinal) &&
                    selected.ContainsKey(target))
                {
                    neighbors.Add(target);
                }
            }

            adjacency.Add(modId, new List<string>(neighbors));
        }

        Dictionary<string, VisitState> states = new(StringComparer.Ordinal);
        Dictionary<string, int> pathIndex = new(StringComparer.Ordinal);
        List<string> path = new();
        HashSet<string> seenCycles = new(StringComparer.Ordinal);
        List<ModValidationDiagnostic> diagnostics = new();

        void Visit(string modId)
        {
            states[modId] = VisitState.Visiting;
            pathIndex[modId] = path.Count;
            path.Add(modId);

            List<string> neighbors = adjacency[modId];
            for (int index = 0; index < neighbors.Count; index++)
            {
                string next = neighbors[index];
                if (!states.TryGetValue(next, out VisitState nextState) || nextState == VisitState.Unvisited)
                {
                    Visit(next);
                }
                else if (nextState == VisitState.Visiting)
                {
                    int cycleStart = pathIndex[next];
                    List<string> cycle = new();
                    for (int pathPosition = cycleStart; pathPosition < path.Count; pathPosition++)
                    {
                        cycle.Add(path[pathPosition]);
                    }

                    int minimumIndex = 0;
                    for (int cycleIndex = 1; cycleIndex < cycle.Count; cycleIndex++)
                    {
                        if (string.CompareOrdinal(cycle[cycleIndex], cycle[minimumIndex]) < 0)
                        {
                            minimumIndex = cycleIndex;
                        }
                    }

                    List<string> rotated = new(cycle.Count);
                    for (int offset = 0; offset < cycle.Count; offset++)
                    {
                        rotated.Add(cycle[(minimumIndex + offset) % cycle.Count]);
                    }

                    string canonicalKey = string.Join("|", rotated);
                    if (seenCycles.Add(canonicalKey))
                    {
                        string pathText = string.Join(" -> ", rotated) + " -> " + rotated[0];
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModDiagnosticCodes.DependencyCycle,
                            FormattableString.Invariant($"Mod dependency cycle detected: {pathText}."),
                            rotated[0]));
                    }
                }
            }

            path.RemoveAt(path.Count - 1);
            pathIndex.Remove(modId);
            states[modId] = VisitState.Visited;
        }

        for (int index = 0; index < modIds.Count; index++)
        {
            string modId = modIds[index];
            if (!states.TryGetValue(modId, out VisitState state) || state == VisitState.Unvisited)
            {
                Visit(modId);
            }
        }

        return diagnostics;
    }

    private static List<Candidate> TopologicalOrder(Dictionary<string, Candidate> selected)
    {
        List<string> modIds = new(selected.Keys);
        modIds.Sort(StringComparer.Ordinal);

        Dictionary<string, int> indegree = new(StringComparer.Ordinal);
        Dictionary<string, List<string>> dependents = new(StringComparer.Ordinal);
        for (int index = 0; index < modIds.Count; index++)
        {
            string modId = modIds[index];
            indegree.Add(modId, 0);
            dependents.Add(modId, new List<string>());
        }

        for (int index = 0; index < modIds.Count; index++)
        {
            string modId = modIds[index];
            Candidate candidate = selected[modId];
            HashSet<string> uniqueTargets = new(StringComparer.Ordinal);
            for (int dependencyIndex = 0; dependencyIndex < candidate.Dependencies.Count; dependencyIndex++)
            {
                string target = candidate.Dependencies[dependencyIndex].ModId;
                if (string.Equals(target, modId, StringComparison.Ordinal) ||
                    !selected.ContainsKey(target) ||
                    !uniqueTargets.Add(target))
                {
                    continue;
                }

                dependents[target].Add(modId);
                indegree[modId]++;
            }
        }

        SortedSet<string> ready = new(StringComparer.Ordinal);
        for (int index = 0; index < modIds.Count; index++)
        {
            string modId = modIds[index];
            if (indegree[modId] == 0)
            {
                ready.Add(modId);
            }
        }

        List<Candidate> ordered = new(modIds.Count);
        while (ready.Count > 0)
        {
            string? current = ready.Min;
            if (current is null)
            {
                break;
            }

            ready.Remove(current);
            ordered.Add(selected[current]);
            List<string> nextNodes = dependents[current];
            nextNodes.Sort(StringComparer.Ordinal);
            for (int index = 0; index < nextNodes.Count; index++)
            {
                string next = nextNodes[index];
                indegree[next]--;
                if (indegree[next] == 0)
                {
                    ready.Add(next);
                }
            }
        }

        return ordered;
    }

    private static ResolvedModPlan BuildPlan(IReadOnlyList<Candidate> ordered, ModSemanticVersion hostApiVersion)
    {
        List<ResolvedMod> mods = new(ordered.Count);
        for (int index = 0; index < ordered.Count; index++)
        {
            Candidate candidate = ordered[index];
            mods.Add(new ResolvedMod(candidate.Manifest, candidate.Package, candidate.Grants));
        }

        string planHash = ModPlanHashBuilder.BuildPlanHash(hostApiVersion, mods);
        return new ResolvedModPlan(mods, planHash);
    }

    private static ModResolutionResult Failure(string code, string message, string? relatedModId)
    {
        return new ModResolutionResult(
            null,
            new[] { new ModValidationDiagnostic(code, message, relatedModId) });
    }

    private sealed record DependencyConstraint(string ModId, ModVersionRange Range, bool Optional);

    private sealed record Candidate(
        ModManifest Manifest,
        string ModId,
        ModSemanticVersion Version,
        IReadOnlyList<DependencyConstraint> Dependencies,
        IReadOnlyList<CapabilityGrant> Grants,
        ModPackage? Package);

    private readonly record struct PackageIdentityKey(string ModId, string Version);

    private enum VisitState
    {
        Unvisited,
        Visiting,
        Visited,
    }

    private sealed class ResolutionSolver
    {
        private readonly IReadOnlyDictionary<string, List<Candidate>> _candidatesByModId;
        private readonly IReadOnlyList<string> _modIds;
        private readonly Dictionary<string, Candidate> _assignment = new(StringComparer.Ordinal);
        private readonly List<ModValidationDiagnostic> _failureDiagnostics = new();

        public ResolutionSolver(
            IReadOnlyDictionary<string, List<Candidate>> candidatesByModId,
            IReadOnlyList<string> modIds)
        {
            _candidatesByModId = candidatesByModId;
            _modIds = modIds;
        }

        public Dictionary<string, Candidate> Assignment => _assignment;

        public IReadOnlyList<ModValidationDiagnostic> FailureDiagnostics => _failureDiagnostics;

        public bool Solve() => SolveAt(0);

        private bool SolveAt(int modIndex)
        {
            if (modIndex == _modIds.Count)
            {
                return true;
            }

            string modId = _modIds[modIndex];
            List<Candidate> options = _candidatesByModId[modId];
            for (int optionIndex = 0; optionIndex < options.Count; optionIndex++)
            {
                Candidate candidate = options[optionIndex];
                List<ModValidationDiagnostic> branchDiagnostics = new();
                ValidateAssignment(candidate, branchDiagnostics);
                if (branchDiagnostics.Count > 0)
                {
                    _failureDiagnostics.AddRange(branchDiagnostics);
                    continue;
                }

                _assignment[modId] = candidate;
                if (SolveAt(modIndex + 1))
                {
                    return true;
                }

                _assignment.Remove(modId);
            }

            return false;
        }

        private void ValidateAssignment(Candidate candidate, List<ModValidationDiagnostic> diagnostics)
        {
            foreach (Candidate assigned in _assignment.Values)
            {
                for (int dependencyIndex = 0; dependencyIndex < assigned.Dependencies.Count; dependencyIndex++)
                {
                    DependencyConstraint dependency = assigned.Dependencies[dependencyIndex];
                    if (!string.Equals(dependency.ModId, candidate.ModId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!dependency.Range.IsSatisfiedBy(candidate.Version))
                    {
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModDiagnosticCodes.VersionConflict,
                            FormattableString.Invariant(
                                $"Mod '{assigned.ModId}' requires '{dependency.ModId}' in range '{dependency.Range.CanonicalText}', but selected version is '{candidate.Version}'."),
                            assigned.ModId));
                    }
                }
            }

            for (int dependencyIndex = 0; dependencyIndex < candidate.Dependencies.Count; dependencyIndex++)
            {
                DependencyConstraint dependency = candidate.Dependencies[dependencyIndex];
                if (string.Equals(dependency.ModId, candidate.ModId, StringComparison.Ordinal))
                {
                    diagnostics.Add(new ModValidationDiagnostic(
                        ModDiagnosticCodes.SelfDependency,
                        FormattableString.Invariant($"Mod '{candidate.ModId}' declares a dependency on itself."),
                        candidate.ModId));
                    continue;
                }

                if (_assignment.TryGetValue(dependency.ModId, out Candidate? selected))
                {
                    if (!dependency.Range.IsSatisfiedBy(selected.Version))
                    {
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModDiagnosticCodes.VersionConflict,
                            FormattableString.Invariant(
                                $"Mod '{candidate.ModId}' requires '{dependency.ModId}' in range '{dependency.Range.CanonicalText}', but selected version is '{selected.Version}'."),
                            candidate.ModId));
                    }
                }
                else if (!_candidatesByModId.ContainsKey(dependency.ModId) && !dependency.Optional)
                {
                    diagnostics.Add(CreateMissingDependencyDiagnostic(candidate, dependency));
                }
            }

            foreach (Candidate assigned in _assignment.Values)
            {
                ValidateSchemaConflicts(candidate, assigned, diagnostics);
                ValidateContentIdConflicts(candidate, assigned, diagnostics);
            }
        }

        private static void ValidateSchemaConflicts(
            Candidate candidate,
            Candidate assigned,
            List<ModValidationDiagnostic> diagnostics)
        {
            IReadOnlyList<SchemaId>? candidateSchemas = candidate.Manifest.OwnedSchemas;
            IReadOnlyList<SchemaId>? assignedSchemas = assigned.Manifest.OwnedSchemas;
            if (candidateSchemas is null || assignedSchemas is null)
            {
                return;
            }

            for (int leftIndex = 0; leftIndex < candidateSchemas.Count; leftIndex++)
            {
                string? schema = candidateSchemas[leftIndex].Value;
                if (string.IsNullOrWhiteSpace(schema))
                {
                    continue;
                }

                for (int rightIndex = 0; rightIndex < assignedSchemas.Count; rightIndex++)
                {
                    if (string.Equals(schema, assignedSchemas[rightIndex].Value, StringComparison.Ordinal))
                    {
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModDiagnosticCodes.SchemaConflict,
                            FormattableString.Invariant(
                                $"Mod '{candidate.ModId}' owned schema '{schema}' conflicts with mod '{assigned.ModId}'."),
                            candidate.ModId));
                        break;
                    }
                }
            }
        }

        private static void ValidateContentIdConflicts(
            Candidate candidate,
            Candidate assigned,
            List<ModValidationDiagnostic> diagnostics)
        {
            IReadOnlyList<ModContentRecord>? candidateContents = candidate.Package?.Contents;
            IReadOnlyList<ModContentRecord>? assignedContents = assigned.Package?.Contents;
            if (candidateContents is null || assignedContents is null)
            {
                return;
            }

            for (int leftIndex = 0; leftIndex < candidateContents.Count; leftIndex++)
            {
                ModContentRecord? left = candidateContents[leftIndex];
                if (left is null || string.IsNullOrWhiteSpace(left.NamespacedContentId))
                {
                    continue;
                }

                for (int rightIndex = 0; rightIndex < assignedContents.Count; rightIndex++)
                {
                    ModContentRecord? right = assignedContents[rightIndex];
                    if (right is null)
                    {
                        continue;
                    }

                    if (string.Equals(
                        left.NamespacedContentId,
                        right.NamespacedContentId,
                        StringComparison.Ordinal))
                    {
                        diagnostics.Add(new ModValidationDiagnostic(
                            ModDiagnosticCodes.ContentIdConflict,
                            FormattableString.Invariant(
                                $"Mod '{candidate.ModId}' content identifier '{left.NamespacedContentId}' conflicts with mod '{assigned.ModId}'."),
                            candidate.ModId));
                        break;
                    }
                }
            }
        }
    }
}

internal static class ModRuntimeDiagnosticOrder
{
    public static IReadOnlyList<ModValidationDiagnostic> Normalize(IEnumerable<ModValidationDiagnostic>? source)
    {
        if (source is null)
        {
            return Array.AsReadOnly(Array.Empty<ModValidationDiagnostic>());
        }

        List<ModValidationDiagnostic> sorted = new();
        foreach (ModValidationDiagnostic diagnostic in source)
        {
            if (diagnostic is not null)
            {
                sorted.Add(diagnostic);
            }
        }

        sorted.Sort(Compare);
        if (sorted.Count <= 1)
        {
            return Array.AsReadOnly(sorted.ToArray());
        }

        List<ModValidationDiagnostic> deduplicated = new(sorted.Count) { sorted[0] };
        for (int index = 1; index < sorted.Count; index++)
        {
            ModValidationDiagnostic previous = deduplicated[^1];
            ModValidationDiagnostic current = sorted[index];
            bool same =
                string.Equals(previous.Code, current.Code, StringComparison.Ordinal) &&
                string.Equals(previous.Message, current.Message, StringComparison.Ordinal) &&
                string.Equals(previous.RelatedModId, current.RelatedModId, StringComparison.Ordinal);
            if (!same)
            {
                deduplicated.Add(current);
            }
        }

        return Array.AsReadOnly(deduplicated.ToArray());
    }

    private static int Compare(ModValidationDiagnostic left, ModValidationDiagnostic right)
    {
        int comparison = string.CompareOrdinal(left.Code, right.Code);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.RelatedModId, right.RelatedModId);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.Message, right.Message);
    }
}

internal static class ModRuntimeCopy
{
    public static IReadOnlyList<T> ReadOnlyList<T>(IReadOnlyList<T>? source)
    {
        if (source is null)
        {
            return null!;
        }

        T[] copy = new T[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            copy[index] = source[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static bool ListEquals<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        EqualityComparer<T> comparer = EqualityComparer<T>.Default;
        for (int index = 0; index < left.Count; index++)
        {
            if (!comparer.Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    public static int ListHashCode<T>(IReadOnlyList<T>? list)
    {
        if (list is null)
        {
            return 0;
        }

        HashCode hash = new();
        for (int index = 0; index < list.Count; index++)
        {
            hash.Add(list[index]);
        }

        return hash.ToHashCode();
    }
}

internal static class ModPlanHashBuilder
{
    private const string HashDomain = "GSR-MOD-PLAN";
    private const int EncodingVersion = 1;

    public static string BuildPlanHash(ModSemanticVersion hostApiVersion, IReadOnlyList<ResolvedMod> mods)
    {
        ModRuntimeCanonicalWriter writer = new();
        writer.WriteString(HashDomain);
        writer.WriteInt32(EncodingVersion);
        writer.WriteInt32(hostApiVersion.Major);
        writer.WriteInt32(hostApiVersion.Minor);
        writer.WriteInt32(hostApiVersion.Patch);
        writer.WriteString(hostApiVersion.Prerelease);
        writer.WriteString(hostApiVersion.BuildMetadata);
        writer.WriteInt32(mods.Count);

        for (int index = 0; index < mods.Count; index++)
        {
            ResolvedMod mod = mods[index];
            ModManifest manifest = mod.Manifest;
            writer.WriteString(manifest.ModId);
            writer.WriteString(manifest.Version);
            writer.WriteString(manifest.ApiRange);
            writer.WriteByte((byte)manifest.TrustLevel);
            writer.WriteString(manifest.ContentHash);
            WriteDependencies(writer, manifest.Dependencies);
            WriteStrings(writer, manifest.RequestedCapabilities);
            WriteSchemas(writer, manifest.OwnedSchemas);
            WriteGrants(writer, mod.CapabilityGrants);
            WritePackage(writer, mod.Package);
        }

        byte[] digest = SHA256.HashData(writer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void WriteDependencies(ModRuntimeCanonicalWriter writer, IReadOnlyList<ModDependency>? dependencies)
    {
        IReadOnlyList<ModDependency> source = dependencies ?? Array.Empty<ModDependency>();
        List<ModDependency?> sorted = new(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            sorted.Add(source[index]);
        }

        sorted.Sort(static (left, right) =>
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            int comparison = string.CompareOrdinal(left.ModId, right.ModId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.VersionRange, right.VersionRange);
            return comparison != 0 ? comparison : left.Optional.CompareTo(right.Optional);
        });

        writer.WriteInt32(sorted.Count);
        for (int index = 0; index < sorted.Count; index++)
        {
            ModDependency? dependency = sorted[index];
            writer.WriteBoolean(dependency is not null);
            if (dependency is null)
            {
                continue;
            }

            writer.WriteString(dependency.ModId);
            writer.WriteString(dependency.VersionRange);
            writer.WriteBoolean(dependency.Optional);
        }
    }

    private static void WriteStrings(ModRuntimeCanonicalWriter writer, IReadOnlyList<string>? values)
    {
        IReadOnlyList<string> source = values ?? Array.Empty<string>();
        List<string?> sorted = new(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            sorted.Add(source[index]);
        }

        sorted.Sort(StringComparer.Ordinal);
        writer.WriteInt32(sorted.Count);
        for (int index = 0; index < sorted.Count; index++)
        {
            writer.WriteString(sorted[index]);
        }
    }

    private static void WriteSchemas(ModRuntimeCanonicalWriter writer, IReadOnlyList<SchemaId>? schemas)
    {
        IReadOnlyList<SchemaId> source = schemas ?? Array.Empty<SchemaId>();
        List<SchemaId> sorted = new(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            sorted.Add(source[index]);
        }

        sorted.Sort(static (left, right) => string.CompareOrdinal(left.Value, right.Value));
        writer.WriteInt32(sorted.Count);
        for (int index = 0; index < sorted.Count; index++)
        {
            writer.WriteString(sorted[index].Value);
        }
    }

    private static void WriteGrants(ModRuntimeCanonicalWriter writer, IReadOnlyList<CapabilityGrant>? grants)
    {
        IReadOnlyList<CapabilityGrant> source = grants ?? Array.Empty<CapabilityGrant>();
        List<CapabilityGrant?> sorted = new(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            sorted.Add(source[index]);
        }

        sorted.Sort(static (left, right) =>
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            int comparison = string.CompareOrdinal(left.CapabilityId, right.CapabilityId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.GrantedBy, right.GrantedBy);
            return comparison != 0 ? comparison : left.Granted.CompareTo(right.Granted);
        });

        writer.WriteInt32(sorted.Count);
        for (int index = 0; index < sorted.Count; index++)
        {
            CapabilityGrant? grant = sorted[index];
            writer.WriteBoolean(grant is not null);
            if (grant is null)
            {
                continue;
            }

            writer.WriteString(grant.CapabilityId);
            writer.WriteBoolean(grant.Granted);
            writer.WriteString(grant.GrantedBy);
        }
    }

    private static void WritePackage(ModRuntimeCanonicalWriter writer, ModPackage? package)
    {
        writer.WriteBoolean(package is not null);
        if (package is null)
        {
            return;
        }

        IReadOnlyList<ModContentRecord> contents = package.Contents ?? Array.Empty<ModContentRecord>();
        List<ModContentRecord?> sortedContents = new(contents.Count);
        for (int index = 0; index < contents.Count; index++)
        {
            sortedContents.Add(contents[index]);
        }

        sortedContents.Sort(static (left, right) =>
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            int comparison = string.CompareOrdinal(left.NamespacedContentId, right.NamespacedContentId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = ((byte)left.Kind).CompareTo((byte)right.Kind);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
            return comparison != 0 ? comparison : left.RequiredForActivation.CompareTo(right.RequiredForActivation);
        });

        writer.WriteInt32(sortedContents.Count);
        for (int index = 0; index < sortedContents.Count; index++)
        {
            ModContentRecord? content = sortedContents[index];
            writer.WriteBoolean(content is not null);
            if (content is null)
            {
                continue;
            }

            writer.WriteByte((byte)content.Kind);
            writer.WriteString(content.NamespacedContentId);
            writer.WriteString(content.Schema.Value);
            writer.WriteInt32(content.SchemaVersion);
            writer.WriteBoolean(content.RequiredForActivation);
            writer.WriteBytes(content.Payload.Span);
        }

        WriteStrings(writer, package.RelativeFilePaths);
    }
}

internal sealed class ModRuntimeCanonicalWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new();

    public void WriteByte(byte value)
    {
        Span<byte> destination = _buffer.GetSpan(1);
        destination[0] = value;
        _buffer.Advance(1);
    }

    public void WriteBoolean(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteInt32(int value)
    {
        Span<byte> destination = _buffer.GetSpan(4);
        BinaryPrimitives.WriteInt32LittleEndian(destination, value);
        _buffer.Advance(4);
    }

    public void WriteString(string? value)
    {
        if (value is null)
        {
            WriteByte(0);
            return;
        }

        WriteByte(1);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(bytes.Length);
        WriteBytes(bytes);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (bytes.Length == 0)
        {
            return;
        }

        Span<byte> destination = _buffer.GetSpan(bytes.Length);
        bytes.CopyTo(destination);
        _buffer.Advance(bytes.Length);
    }

    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
}
