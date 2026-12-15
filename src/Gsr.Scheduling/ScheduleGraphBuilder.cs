using Gsr.Abstractions.Results;
using Gsr.Scheduling.Contracts;

namespace Gsr.Scheduling.Contracts
{
    /// <summary>
    /// Node in a validated schedule graph. <see cref="DependsOn"/> lists processor identifiers that must complete
    /// before <see cref="ProcessorId"/> and is ordered ordinal.
    /// </summary>
    public sealed record ScheduleNode(string ProcessorId, IReadOnlyList<string> DependsOn);

    /// <summary>
    /// Deterministic layered execution plan. Every processor of a lower phase appears in a strictly earlier level
    /// than every processor of a higher phase; within a level processors are ordered by ProcessorId ordinal.
    /// </summary>
    public sealed record SchedulePlan(
        long DefinitionEpoch,
        IReadOnlyList<IReadOnlyList<ISimulationProcessor>> Levels);

    /// <summary>Builds a validated schedule plan from processor descriptors and resource declarations.</summary>
    public interface IScheduleBuilder
    {
        Result<SchedulePlan> Build(long definitionEpoch, IReadOnlyList<ISimulationProcessor> processors);
    }

    /// <summary>
    /// Executes one level of a schedule plan. Execution itself is outside the scope of the graph builder.
    /// </summary>
    public interface IProcessorExecutor
    {
        void ExecuteLevel(
            IReadOnlyList<ISimulationProcessor> processors,
            in ProcessorContext context,
            IReadOnlyDictionary<string, IntentBuffer> outputs);
    }
}

namespace Gsr.Scheduling.Runtime
{
    /// <summary>
    /// Validates processor descriptors and builds a deterministic layered schedule graph.
    /// Phase order is a hard barrier; within one phase, read/read accesses may share a level, while any write
    /// access serializes conflicting processors with an edge directed by (SystemId, ProcessorId) ordinal order.
    /// Explicit Before/After constraints and deterministic conflict edges are combined before topological layering.
    /// The builder never executes processors, never schedules tasks, and never mutates the input list.
    /// </summary>
    public sealed class ScheduleGraphBuilder : IScheduleBuilder
    {
        public Result<SchedulePlan> Build(long definitionEpoch, IReadOnlyList<ISimulationProcessor> processors)
        {
            if (processors is null)
            {
                return Failure(ErrorCode.InvalidArgument, "Processor list is null.");
            }

            if (processors.Count == 0)
            {
                return Result<SchedulePlan>.Success(new SchedulePlan(
                    definitionEpoch,
                    Array.AsReadOnly(Array.Empty<IReadOnlyList<ISimulationProcessor>>())));
            }

            List<Node> nodes = new(processors.Count);
            Dictionary<string, int> seenProcessorIds = new(StringComparer.Ordinal);
            for (int index = 0; index < processors.Count; index++)
            {
                ISimulationProcessor? processor = processors[index];
                if (processor is null)
                {
                    return Failure(
                        ErrorCode.InvalidArgument,
                        FormattableString.Invariant($"Processor at index {index} is null."));
                }

                ProcessorDescriptor? descriptor = processor.Descriptor;
                if (descriptor is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        FormattableString.Invariant($"Processor at index {index} returned a null descriptor."));
                }

                GsrError? validationError = ValidateDescriptor(descriptor, index);
                if (validationError is not null)
                {
                    return Result<SchedulePlan>.Failure(validationError.Value);
                }

                if (!seenProcessorIds.TryAdd(descriptor.ProcessorId, index))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        FormattableString.Invariant(
                            $"ProcessorId '{descriptor.ProcessorId}' is registered more than once."));
                }

                nodes.Add(new Node(processor, descriptor, BuildAccesses(descriptor.Accesses)));
            }

            nodes.Sort(static (left, right) =>
                string.CompareOrdinal(left.Descriptor.ProcessorId, right.Descriptor.ProcessorId));

            Dictionary<string, int> sortedIndexById = new(StringComparer.Ordinal);
            for (int index = 0; index < nodes.Count; index++)
            {
                sortedIndexById.Add(nodes[index].Descriptor.ProcessorId, index);
            }

            List<ExplicitEdge> explicitEdges = new();
            for (int index = 0; index < nodes.Count; index++)
            {
                Node node = nodes[index];
                ProcessorDescriptor descriptor = node.Descriptor;

                List<string> beforeDependencies = SortedDistinct(descriptor.Before);
                foreach (string targetId in beforeDependencies)
                {
                    if (!sortedIndexById.TryGetValue(targetId, out int targetIndex))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            FormattableString.Invariant(
                                $"Processor '{descriptor.ProcessorId}' declares Before dependency on unknown processor '{targetId}'."));
                    }

                    Node target = nodes[targetIndex];
                    int phaseComparison = ((byte)descriptor.Phase).CompareTo((byte)target.Descriptor.Phase);
                    if (phaseComparison > 0)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            FormattableString.Invariant(
                                $"Processor '{descriptor.ProcessorId}' (phase {(byte)descriptor.Phase}) declares Before '{targetId}' (phase {(byte)target.Descriptor.Phase}), reversing the fixed phase order."));
                    }

                    if (phaseComparison == 0)
                    {
                        explicitEdges.Add(new ExplicitEdge(
                            descriptor.ProcessorId,
                            targetId,
                            FormattableString.Invariant($"'{descriptor.ProcessorId}' declares Before '{targetId}'")));
                    }
                }

                List<string> afterDependencies = SortedDistinct(descriptor.After);
                foreach (string targetId in afterDependencies)
                {
                    if (!sortedIndexById.TryGetValue(targetId, out int targetIndex))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            FormattableString.Invariant(
                                $"Processor '{descriptor.ProcessorId}' declares After dependency on unknown processor '{targetId}'."));
                    }

                    Node target = nodes[targetIndex];
                    int phaseComparison = ((byte)target.Descriptor.Phase).CompareTo((byte)descriptor.Phase);
                    if (phaseComparison > 0)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            FormattableString.Invariant(
                                $"Processor '{descriptor.ProcessorId}' (phase {(byte)descriptor.Phase}) declares After '{targetId}' (phase {(byte)target.Descriptor.Phase}), reversing the fixed phase order."));
                    }

                    if (phaseComparison == 0)
                    {
                        explicitEdges.Add(new ExplicitEdge(
                            targetId,
                            descriptor.ProcessorId,
                            FormattableString.Invariant($"'{descriptor.ProcessorId}' declares After '{targetId}'")));
                    }
                }
            }

            List<ProcessorPhase> phases = new();
            foreach (Node node in nodes)
            {
                if (!phases.Contains(node.Descriptor.Phase))
                {
                    phases.Add(node.Descriptor.Phase);
                }
            }

            phases.Sort(static (left, right) => ((byte)left).CompareTo((byte)right));

            List<IReadOnlyList<ISimulationProcessor>> levels = new();
            foreach (ProcessorPhase phase in phases)
            {
                List<Node> phaseNodes = new();
                foreach (Node node in nodes)
                {
                    if (node.Descriptor.Phase == phase)
                    {
                        phaseNodes.Add(node);
                    }
                }

                GsrError? phaseError = BuildPhaseLevels(phaseNodes, explicitEdges, levels);
                if (phaseError is not null)
                {
                    return Result<SchedulePlan>.Failure(phaseError.Value);
                }
            }

            return Result<SchedulePlan>.Success(new SchedulePlan(
                definitionEpoch,
                Array.AsReadOnly(levels.ToArray())));
        }

        private static GsrError? ValidateDescriptor(ProcessorDescriptor descriptor, int index)
        {
            if (string.IsNullOrWhiteSpace(descriptor.SystemId))
            {
                return Validation(FormattableString.Invariant(
                    $"Processor at index {index} has an empty SystemId."));
            }

            if (string.IsNullOrWhiteSpace(descriptor.ProcessorId))
            {
                return Validation(FormattableString.Invariant(
                    $"Processor at index {index} has an empty ProcessorId."));
            }

            if (!IsValidPhase(descriptor.Phase))
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has unsupported processor phase value {(byte)descriptor.Phase}."));
            }

            if (string.IsNullOrWhiteSpace(descriptor.TimeDomainId.Value))
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has an empty TimeDomainId."));
            }

            if (descriptor.FrequencyTicks <= 0)
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has non-positive FrequencyTicks {descriptor.FrequencyTicks}."));
            }

            if (descriptor.MaxCommands < 0)
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has negative MaxCommands {descriptor.MaxCommands}."));
            }

            if (descriptor.MaxEvents < 0)
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has negative MaxEvents {descriptor.MaxEvents}."));
            }

            if (!IsValidDeterminism(descriptor.Determinism))
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has unsupported determinism class value {(byte)descriptor.Determinism}."));
            }

            if (!IsValidFailurePolicy(descriptor.FailurePolicy))
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has unsupported failure policy value {(byte)descriptor.FailurePolicy}."));
            }

            if (descriptor.Accesses is null)
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has a null Accesses list."));
            }

            foreach (ResourceAccess access in descriptor.Accesses)
            {
                if (access.Mode != AccessMode.Read && access.Mode != AccessMode.Write)
                {
                    return Validation(FormattableString.Invariant(
                        $"Processor '{descriptor.ProcessorId}' has unsupported access mode value {(byte)access.Mode}."));
                }

                if (string.IsNullOrWhiteSpace(access.Key.ResourceKindId)
                    || string.IsNullOrWhiteSpace(access.Key.ScopeKey)
                    || string.IsNullOrWhiteSpace(access.Key.ResourceKey))
                {
                    return Validation(FormattableString.Invariant(
                        $"Processor '{descriptor.ProcessorId}' has an incomplete ResourceAccessKey."));
                }
            }

            if (descriptor.Before is null)
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has a null Before list."));
            }

            GsrError? beforeError = ValidateOrderingList(descriptor.Before, nameof(descriptor.Before), descriptor.ProcessorId);
            if (beforeError is not null)
            {
                return beforeError;
            }

            if (descriptor.After is null)
            {
                return Validation(FormattableString.Invariant(
                    $"Processor '{descriptor.ProcessorId}' has a null After list."));
            }

            return ValidateOrderingList(descriptor.After, nameof(descriptor.After), descriptor.ProcessorId);
        }

        private static GsrError? ValidateOrderingList(
            IReadOnlyList<string> entries,
            string listName,
            string processorId)
        {
            for (int index = 0; index < entries.Count; index++)
            {
                string? targetId = entries[index];
                if (string.IsNullOrWhiteSpace(targetId))
                {
                    return Validation(FormattableString.Invariant(
                        $"Processor '{processorId}' has a blank {listName} entry at index {index}."));
                }

                if (string.Equals(targetId, processorId, StringComparison.Ordinal))
                {
                    return Validation(FormattableString.Invariant(
                        $"Processor '{processorId}' declares a self-dependency in {listName}."));
                }
            }

            return null;
        }

        private static GsrError? BuildPhaseLevels(
            List<Node> phaseNodes,
            List<ExplicitEdge> allExplicitEdges,
            List<IReadOnlyList<ISimulationProcessor>> levels)
        {
            Dictionary<string, int> localIndexById = new(StringComparer.Ordinal);
            for (int index = 0; index < phaseNodes.Count; index++)
            {
                localIndexById.Add(phaseNodes[index].Descriptor.ProcessorId, index);
            }

            Dictionary<(int From, int To), EdgeInfo> edges = new();

            foreach (ExplicitEdge explicitEdge in allExplicitEdges)
            {
                bool hasFrom = localIndexById.TryGetValue(explicitEdge.FromId, out int from);
                bool hasTo = localIndexById.TryGetValue(explicitEdge.ToId, out int to);
                if (!hasFrom && !hasTo)
                {
                    continue;
                }

                if (!hasFrom || !hasTo)
                {
                    return new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Scheduling explicit edge endpoints do not belong to the same phase.");
                }

                GetEdge(edges, from, to).AddExplicit(explicitEdge.Reason);
            }

            Dictionary<ResourceAccessKey, List<AccessUse>> usesByKey = new();
            for (int localIndex = 0; localIndex < phaseNodes.Count; localIndex++)
            {
                foreach (AccessEntry access in phaseNodes[localIndex].Accesses)
                {
                    if (!usesByKey.TryGetValue(access.Key, out List<AccessUse>? uses))
                    {
                        uses = new List<AccessUse>();
                        usesByKey.Add(access.Key, uses);
                    }

                    uses.Add(new AccessUse(localIndex, access.Mode));
                }
            }

            List<ResourceAccessKey> orderedKeys = new(usesByKey.Keys);
            orderedKeys.Sort(static (left, right) => left.CompareTo(right));
            foreach (ResourceAccessKey key in orderedKeys)
            {
                List<AccessUse> uses = usesByKey[key];
                for (int firstIndex = 0; firstIndex < uses.Count; firstIndex++)
                {
                    AccessUse first = uses[firstIndex];
                    for (int secondIndex = firstIndex + 1; secondIndex < uses.Count; secondIndex++)
                    {
                        AccessUse second = uses[secondIndex];
                        if (first.Mode == AccessMode.Read && second.Mode == AccessMode.Read)
                        {
                            continue;
                        }

                        Node firstNode = phaseNodes[first.LocalIndex];
                        Node secondNode = phaseNodes[second.LocalIndex];
                        int order = CompareConflictOrder(firstNode, secondNode);
                        int from = order < 0 ? first.LocalIndex : second.LocalIndex;
                        int to = order < 0 ? second.LocalIndex : first.LocalIndex;
                        GetEdge(edges, from, to).AddConflict(key);
                    }
                }
            }

            List<(int From, int To)> edgeKeys = new(edges.Keys);
            edgeKeys.Sort(static (left, right) =>
            {
                int comparison = left.From.CompareTo(right.From);
                return comparison != 0 ? comparison : left.To.CompareTo(right.To);
            });

            List<int>[] adjacency = new List<int>[phaseNodes.Count];
            for (int index = 0; index < adjacency.Length; index++)
            {
                adjacency[index] = new List<int>();
            }

            foreach ((int from, int to) in edgeKeys)
            {
                adjacency[from].Add(to);
            }

            List<int>? cycle = FindCycle(phaseNodes.Count, adjacency);
            if (cycle is not null)
            {
                return CreateCycleError(phaseNodes, cycle, edges);
            }

            int[] indegree = new int[phaseNodes.Count];
            for (int from = 0; from < adjacency.Length; from++)
            {
                foreach (int to in adjacency[from])
                {
                    indegree[to]++;
                }
            }

            int[] nodeLevels = new int[phaseNodes.Count];
            SortedSet<int> ready = new();
            for (int index = 0; index < indegree.Length; index++)
            {
                if (indegree[index] == 0)
                {
                    ready.Add(index);
                }
            }

            int processed = 0;
            while (ready.Count > 0)
            {
                int current = ready.Min;
                ready.Remove(current);
                processed++;
                foreach (int next in adjacency[current])
                {
                    int candidateLevel = nodeLevels[current] + 1;
                    if (nodeLevels[next] < candidateLevel)
                    {
                        nodeLevels[next] = candidateLevel;
                    }

                    indegree[next]--;
                    if (indegree[next] == 0)
                    {
                        ready.Add(next);
                    }
                }
            }

            if (processed != phaseNodes.Count)
            {
                return new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Scheduling topological layering did not process every processor after cycle validation.");
            }

            int maxLevel = 0;
            for (int index = 0; index < nodeLevels.Length; index++)
            {
                if (nodeLevels[index] > maxLevel)
                {
                    maxLevel = nodeLevels[index];
                }
            }

            List<ISimulationProcessor>[] buckets = new List<ISimulationProcessor>[maxLevel + 1];
            for (int level = 0; level < buckets.Length; level++)
            {
                buckets[level] = new List<ISimulationProcessor>();
            }

            for (int localIndex = 0; localIndex < phaseNodes.Count; localIndex++)
            {
                buckets[nodeLevels[localIndex]].Add(phaseNodes[localIndex].Processor);
            }

            foreach (List<ISimulationProcessor> bucket in buckets)
            {
                levels.Add(Array.AsReadOnly(bucket.ToArray()));
            }

            return null;
        }

        private static AccessEntry[] BuildAccesses(IReadOnlyList<ResourceAccess> accesses)
        {
            Dictionary<ResourceAccessKey, AccessMode> effective = new();
            foreach (ResourceAccess access in accesses)
            {
                if (!effective.TryGetValue(access.Key, out AccessMode existing) || access.Mode == AccessMode.Write)
                {
                    effective[access.Key] = access.Mode;
                }
            }

            List<AccessEntry> entries = new(effective.Count);
            foreach (KeyValuePair<ResourceAccessKey, AccessMode> entry in effective)
            {
                entries.Add(new AccessEntry(entry.Key, entry.Value));
            }

            entries.Sort(static (left, right) => left.Key.CompareTo(right.Key));
            return entries.ToArray();
        }

        private static List<int>? FindCycle(int nodeCount, List<int>[] adjacency)
        {
            byte[] state = new byte[nodeCount];
            List<int> path = new();
            List<int> nextNeighborIndex = new();
            Stack<int> stack = new();

            for (int start = 0; start < nodeCount; start++)
            {
                if (state[start] != 0)
                {
                    continue;
                }

                state[start] = 1;
                path.Add(start);
                stack.Push(start);
                nextNeighborIndex.Add(0);

                while (stack.Count > 0)
                {
                    int current = stack.Peek();
                    int neighborIndex = nextNeighborIndex[nextNeighborIndex.Count - 1];
                    if (neighborIndex < adjacency[current].Count)
                    {
                        nextNeighborIndex[nextNeighborIndex.Count - 1] = neighborIndex + 1;
                        int next = adjacency[current][neighborIndex];
                        if (state[next] == 0)
                        {
                            state[next] = 1;
                            path.Add(next);
                            stack.Push(next);
                            nextNeighborIndex.Add(0);
                        }
                        else if (state[next] == 1)
                        {
                            int cycleStart = path.IndexOf(next);
                            List<int> cycle = new(path.Count - cycleStart + 1);
                            for (int index = cycleStart; index < path.Count; index++)
                            {
                                cycle.Add(path[index]);
                            }

                            cycle.Add(next);
                            return cycle;
                        }
                    }
                    else
                    {
                        state[current] = 2;
                        stack.Pop();
                        nextNeighborIndex.RemoveAt(nextNeighborIndex.Count - 1);
                        path.RemoveAt(path.Count - 1);
                    }
                }
            }

            return null;
        }

        private static GsrError CreateCycleError(
            List<Node> phaseNodes,
            List<int> cycle,
            Dictionary<(int From, int To), EdgeInfo> edges)
        {
            List<string> pathParts = new(cycle.Count);
            foreach (int nodeIndex in cycle)
            {
                pathParts.Add(phaseNodes[nodeIndex].Descriptor.ProcessorId);
            }

            string path = string.Join(" -> ", pathParts);
            SortedSet<ResourceAccessKey> cycleKeys = new();
            List<string> edgeDetails = new();

            for (int index = 0; index < cycle.Count - 1; index++)
            {
                int from = cycle[index];
                int to = cycle[index + 1];
                EdgeInfo edge = edges[(from, to)];
                List<string> reasons = new();

                if (edge.ExplicitReasons.Count > 0)
                {
                    edge.ExplicitReasons.Sort(StringComparer.Ordinal);
                    reasons.Add("explicit: " + string.Join("; ", edge.ExplicitReasons));
                }

                if (edge.ConflictKeys.Count > 0)
                {
                    foreach (ResourceAccessKey key in edge.ConflictKeys)
                    {
                        cycleKeys.Add(key);
                    }

                    reasons.Add("conflict: " + string.Join(", ", edge.ConflictKeys));
                }

                string fromId = phaseNodes[from].Descriptor.ProcessorId;
                string toId = phaseNodes[to].Descriptor.ProcessorId;
                edgeDetails.Add(FormattableString.Invariant(
                    $"'{fromId}' -> '{toId}' [{string.Join(" | ", reasons)}]"));
            }

            string keySummary = cycleKeys.Count == 0 ? "none" : string.Join(", ", cycleKeys);
            string message = FormattableString.Invariant(
                $"Processor schedule contains a dependency cycle: {path} (ResourceKeys: {keySummary}).");
            string detail = FormattableString.Invariant(
                $"Cycle edges: {string.Join("; ", edgeDetails)}.");
            return new GsrError(ErrorCode.ValidationFailed, message, detail);
        }

        private static int CompareConflictOrder(Node left, Node right)
        {
            int comparison = string.CompareOrdinal(left.Descriptor.SystemId, right.Descriptor.SystemId);
            if (comparison != 0)
            {
                return comparison;
            }

            return string.CompareOrdinal(left.Descriptor.ProcessorId, right.Descriptor.ProcessorId);
        }

        private static List<string> SortedDistinct(IReadOnlyList<string> values)
        {
            List<string> result = new(values.Count);
            for (int index = 0; index < values.Count; index++)
            {
                result.Add(values[index]);
            }

            result.Sort(StringComparer.Ordinal);
            if (result.Count < 2)
            {
                return result;
            }

            int writeIndex = 1;
            for (int readIndex = 1; readIndex < result.Count; readIndex++)
            {
                if (!string.Equals(result[readIndex], result[writeIndex - 1], StringComparison.Ordinal))
                {
                    result[writeIndex] = result[readIndex];
                    writeIndex++;
                }
            }

            result.RemoveRange(writeIndex, result.Count - writeIndex);
            return result;
        }

        private static EdgeInfo GetEdge(
            Dictionary<(int From, int To), EdgeInfo> edges,
            int from,
            int to)
        {
            if (!edges.TryGetValue((from, to), out EdgeInfo? info))
            {
                info = new EdgeInfo();
                edges.Add((from, to), info);
            }

            return info;
        }

        private static bool IsValidPhase(ProcessorPhase phase)
        {
            return phase is ProcessorPhase.InputFreeze
                or ProcessorPhase.TimeAdvance
                or ProcessorPhase.TimerDelivery
                or ProcessorPhase.DomainPreUpdate
                or ProcessorPhase.DomainResolve
                or ProcessorPhase.Commit
                or ProcessorPhase.CausalEvents
                or ProcessorPhase.LifecycleMaintenance
                or ProcessorPhase.InvariantCheck;
        }

        private static bool IsValidDeterminism(DeterminismClass determinism)
        {
            return determinism is DeterminismClass.Deterministic
                or DeterminismClass.DeterministicWithinHost
                or DeterminismClass.NonAuthoritative;
        }

        private static bool IsValidFailurePolicy(ProcessorFailurePolicy failurePolicy)
        {
            return failurePolicy is ProcessorFailurePolicy.FaultWorld
                or ProcessorFailurePolicy.DisableProcessor
                or ProcessorFailurePolicy.AbortTick;
        }

        private static Result<SchedulePlan> Failure(ErrorCode code, string message)
        {
            return Result<SchedulePlan>.Failure(new GsrError(code, message));
        }

        private static GsrError Validation(string message)
        {
            return new GsrError(ErrorCode.ValidationFailed, message);
        }

        private sealed class Node
        {
            public Node(ISimulationProcessor processor, ProcessorDescriptor descriptor, AccessEntry[] accesses)
            {
                Processor = processor;
                Descriptor = descriptor;
                Accesses = accesses;
            }

            public ISimulationProcessor Processor { get; }

            public ProcessorDescriptor Descriptor { get; }

            public AccessEntry[] Accesses { get; }
        }

        private readonly record struct AccessEntry(ResourceAccessKey Key, AccessMode Mode);

        private readonly record struct AccessUse(int LocalIndex, AccessMode Mode);

        private readonly record struct ExplicitEdge(string FromId, string ToId, string Reason);

        private sealed class EdgeInfo
        {
            public List<string> ExplicitReasons { get; } = new();

            public SortedSet<ResourceAccessKey> ConflictKeys { get; } = new();

            public void AddExplicit(string reason)
            {
                if (!ExplicitReasons.Contains(reason, StringComparer.Ordinal))
                {
                    ExplicitReasons.Add(reason);
                }
            }

            public void AddConflict(ResourceAccessKey key)
            {
                ConflictKeys.Add(key);
            }
        }
    }
}
