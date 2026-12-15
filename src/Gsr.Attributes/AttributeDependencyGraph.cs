using Gsr.Abstractions.Results;

namespace Gsr.Attributes.Contracts;

/// <summary>
/// Deterministic validation and topological ordering for attribute dependency graphs. Dependencies must reference
/// graph nodes, cycles are rejected with a deterministic cycle path, and ready nodes are emitted by ordinal
/// <see cref="AttributeId"/> order so the result never depends on input enumeration order.
/// </summary>
public static class AttributeDependencyGraph
{
    /// <summary>
    /// Validates a complete dependency node set and returns its immutable topological order.
    /// </summary>
    public static Result<IReadOnlyList<AttributeId>> Sort(IEnumerable<AttributeDependencyNode> nodes)
    {
        if (nodes is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Attribute dependency node collection is null.");
        }

        List<AttributeDependencyNode> nodeList = new(nodes);
        return ValidateAndSort(nodeList, unitsByAttribute: null);
    }

    internal static Result<IReadOnlyList<AttributeId>> ValidateDefinitions(
        IReadOnlyList<AttributeDefinition> definitions)
    {
        if (definitions is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Attribute definition collection is null.");
        }

        List<AttributeDependencyNode> nodes = new(definitions.Count);
        Dictionary<AttributeId, string> unitsByAttribute = new();
        foreach (AttributeDefinition definition in definitions)
        {
            if (definition is null)
            {
                return Failure(ErrorCode.InvalidArgument, "Attribute definition is null.");
            }

            nodes.Add(new AttributeDependencyNode(definition.Id, definition.DerivedDependencies));
            unitsByAttribute[definition.Id] = definition.UnitId;
        }

        return ValidateAndSort(nodes, unitsByAttribute);
    }

    private static Result<IReadOnlyList<AttributeId>> ValidateAndSort(
        IReadOnlyList<AttributeDependencyNode> nodes,
        IReadOnlyDictionary<AttributeId, string>? unitsByAttribute)
    {
        Dictionary<AttributeId, List<AttributeId>> dependenciesById = new();
        foreach (AttributeDependencyNode node in nodes)
        {
            if (node is null)
            {
                return Failure(ErrorCode.ValidationFailed, "Attribute dependency node is null.");
            }

            if (!node.Attribute.IsValid)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Attribute dependency node identifier is invalid.",
                    $"AttributeId: '{node.Attribute.Value}'.");
            }

            if (node.Dependencies is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Attribute derived dependencies list is null.",
                    $"Attribute: '{node.Attribute.Value}'.");
            }

            List<AttributeId> dependencies = new(node.Dependencies.Count);
            HashSet<AttributeId> seenDependencies = new();
            foreach (AttributeId dependency in node.Dependencies)
            {
                if (!dependency.IsValid)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Attribute derived dependency identifier is invalid.",
                        $"Attribute: '{node.Attribute.Value}'.");
                }

                if (!seenDependencies.Add(dependency))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        "Attribute derived dependency is duplicated.",
                        $"Attribute: '{node.Attribute.Value}'; dependency: '{dependency.Value}'.");
                }

                dependencies.Add(dependency);
            }

            dependencies.Sort(static (left, right) => left.CompareTo(right));
            if (!dependenciesById.TryAdd(node.Attribute, dependencies))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "Attribute dependency node identifier is duplicated.",
                    $"AttributeId: '{node.Attribute.Value}'.");
            }
        }

        List<AttributeId> allAttributes = new(dependenciesById.Keys);
        allAttributes.Sort(static (left, right) => left.CompareTo(right));

        List<AttributeId> missingDependencies = new();
        HashSet<AttributeId> seenMissing = new();
        foreach (AttributeId attribute in allAttributes)
        {
            foreach (AttributeId dependency in dependenciesById[attribute])
            {
                if (!dependenciesById.ContainsKey(dependency) && seenMissing.Add(dependency))
                {
                    missingDependencies.Add(dependency);
                }
            }
        }

        if (missingDependencies.Count > 0)
        {
            missingDependencies.Sort(static (left, right) => left.CompareTo(right));
            string missingText = string.Join(", ", missingDependencies.Select(id => id.Value));
            return Failure(
                ErrorCode.ValidationFailed,
                "Attribute derived dependency is not registered.",
                "Missing dependencies: " + missingText + ".");
        }

        if (unitsByAttribute is not null)
        {
            foreach (AttributeId attribute in allAttributes)
            {
                string attributeUnit = unitsByAttribute[attribute];
                foreach (AttributeId dependency in dependenciesById[attribute])
                {
                    string dependencyUnit = unitsByAttribute[dependency];
                    if (!string.Equals(attributeUnit, dependencyUnit, StringComparison.Ordinal))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            "Attribute derived dependency unit does not match the attribute unit.",
                            $"Attribute '{attribute.Value}' uses unit '{attributeUnit}'; " +
                            $"dependency '{dependency.Value}' uses unit '{dependencyUnit}'.");
                    }
                }
            }
        }

        int count = allAttributes.Count;
        Dictionary<AttributeId, int> indexByAttribute = new(count);
        for (int index = 0; index < count; index++)
        {
            indexByAttribute.Add(allAttributes[index], index);
        }

        int[][] dependencyIndices = new int[count][];
        for (int index = 0; index < count; index++)
        {
            List<AttributeId> dependencies = dependenciesById[allAttributes[index]];
            int[] indices = new int[dependencies.Count];
            for (int dependencyIndex = 0; dependencyIndex < dependencies.Count; dependencyIndex++)
            {
                indices[dependencyIndex] = indexByAttribute[dependencies[dependencyIndex]];
            }

            dependencyIndices[index] = indices;
        }

        List<int>? cycle = FindCycle(dependencyIndices);
        if (cycle is not null)
        {
            string cyclePath = string.Join(" -> ", cycle.Select(index => allAttributes[index].Value));
            return Failure(
                ErrorCode.ValidationFailed,
                "Attribute dependency graph contains a cycle: " + cyclePath + ".",
                "Cycle path: " + cyclePath + ".");
        }

        List<int>[] dependents = new List<int>[count];
        int[] indegree = new int[count];
        for (int index = 0; index < count; index++)
        {
            dependents[index] = new List<int>();
        }

        for (int attributeIndex = 0; attributeIndex < count; attributeIndex++)
        {
            foreach (int dependencyIndex in dependencyIndices[attributeIndex])
            {
                dependents[dependencyIndex].Add(attributeIndex);
                indegree[attributeIndex]++;
            }
        }

        SortedSet<int> ready = new();
        for (int index = 0; index < count; index++)
        {
            if (indegree[index] == 0)
            {
                ready.Add(index);
            }
        }

        List<AttributeId> ordered = new(count);
        while (ready.Count > 0)
        {
            int current = ready.Min;
            ready.Remove(current);
            ordered.Add(allAttributes[current]);
            foreach (int dependent in dependents[current])
            {
                indegree[dependent]--;
                if (indegree[dependent] == 0)
                {
                    ready.Add(dependent);
                }
            }
        }

        if (ordered.Count != count)
        {
            return Failure(
                ErrorCode.CoreInvariantViolation,
                "Attribute dependency topological order did not process every attribute after cycle validation.");
        }

        return Result<IReadOnlyList<AttributeId>>.Success(Array.AsReadOnly(ordered.ToArray()));
    }

    private static List<int>? FindCycle(IReadOnlyList<int[]> dependencyIndices)
    {
        int count = dependencyIndices.Count;
        int[] state = new int[count];
        int[] nextDependency = new int[count];
        Stack<int> path = new();

        for (int start = 0; start < count; start++)
        {
            if (state[start] != 0)
            {
                continue;
            }

            state[start] = 1;
            path.Push(start);
            while (path.Count > 0)
            {
                int current = path.Peek();
                int[] dependencies = dependencyIndices[current];
                if (nextDependency[current] < dependencies.Length)
                {
                    int dependency = dependencies[nextDependency[current]];
                    nextDependency[current]++;
                    if (state[dependency] == 0)
                    {
                        state[dependency] = 1;
                        path.Push(dependency);
                    }
                    else if (state[dependency] == 1)
                    {
                        int[] bottomToTop = path.ToArray();
                        Array.Reverse(bottomToTop);
                        int cycleStart = Array.IndexOf(bottomToTop, dependency);
                        List<int> cycle = new(bottomToTop.Length - cycleStart + 1);
                        for (int index = cycleStart; index < bottomToTop.Length; index++)
                        {
                            cycle.Add(bottomToTop[index]);
                        }

                        cycle.Add(dependency);
                        return cycle;
                    }
                }
                else
                {
                    state[current] = 2;
                    path.Pop();
                }
            }
        }

        return null;
    }

    private static Result<IReadOnlyList<AttributeId>> Failure(
        ErrorCode code,
        string message,
        string? detail = null)
        => Result<IReadOnlyList<AttributeId>>.Failure(new GsrError(code, message, detail));
}
