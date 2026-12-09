// AR-08: жодних циклів між типами застосунку (компоненти сильного зв'язку з двох і більше типів).
// AR-01 бачить цикли лише між просторами імен; цикли типів усередині одного простору (так було з MainWindow ↔ SearchWindow)
// він не помічав. Не видно: значення const, типи лише в BAML, рефлексію й рядкові імена.
using ArchUnitNET.Domain;

namespace ByteCommander.ArchitectureTests;

public class CycleRules
{
    /// <summary>Вкладені та згенеровані компілятором типи рахуються як зовнішній тип.</summary>
    static string Owner(string fullName)
    {
        var plus = fullName.IndexOf('+');
        return plus < 0 ? fullName : fullName[..plus];
    }

    [Fact] // AR-08: baseline порожній і має лишатися порожнім.
    public void No_cycles_between_types() =>
        Baseline.Assert("AR-08", TypesInCycles(BuildGraph()));

    static Dictionary<string, HashSet<string>> BuildGraph()
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var type in DependencyRules.Arch.Types.Where(t => t.FullName.StartsWith("ByteCommander.", StringComparison.Ordinal)))
        {
            var from = Owner(type.FullName);
            if (!graph.TryGetValue(from, out var edges)) graph[from] = edges = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dependency in type.Dependencies)
            {
                var to = Owner(dependency.Target.FullName);
                if (to != from && to.StartsWith("ByteCommander.", StringComparison.Ordinal)) edges.Add(to);
            }
        }
        foreach (var target in graph.Values.SelectMany(e => e).Where(t => !graph.ContainsKey(t)).Distinct().ToList())
            graph[target] = new HashSet<string>(StringComparer.Ordinal);
        return graph;
    }

    /// <summary>Алгоритм Тар'яна: типи з компонент сильного зв'язку розміром понад один.</summary>
    static IEnumerable<string> TypesInCycles(Dictionary<string, HashSet<string>> graph)
    {
        var index = 0;
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();

        void Visit(string v)
        {
            indices[v] = low[v] = index++;
            stack.Push(v);
            onStack.Add(v);
            foreach (var w in graph[v])
            {
                if (!indices.ContainsKey(w)) { Visit(w); low[v] = Math.Min(low[v], low[w]); }
                else if (onStack.Contains(w)) low[v] = Math.Min(low[v], indices[w]);
            }
            if (low[v] != indices[v]) return;
            var component = new List<string>();
            string node;
            do { node = stack.Pop(); onStack.Remove(node); component.Add(node); } while (node != v);
            if (component.Count > 1) result.AddRange(component);
        }

        foreach (var v in graph.Keys.Order(StringComparer.Ordinal))
            if (!indices.ContainsKey(v)) Visit(v);
        return result;
    }
}
