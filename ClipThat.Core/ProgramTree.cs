namespace ClipThat.Core;

/// <param name="Started">When it started, or 0 when Windows won't say.</param>
public sealed record ProgramItem(int Id, int Parent, string Name, long Started);

/// <summary>Which running program started which.</summary>
public sealed class ProgramTree
{
    private const int Deepest = 64;
    private readonly Dictionary<int, ProgramItem> _all;
    private readonly ILookup<int, ProgramItem> _children;

    public ProgramTree(IEnumerable<ProgramItem> programs)
    {
        _all = programs.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        _children = _all.Values.Where(p => Parent(p) is not null).ToLookup(p => p.Parent);
    }

    /// <summary>
    /// What started this program, or null once that has closed. Windows gives the numbers of closed programs to new ones, so the number may
    /// now belong to something unrelated, or even to a part of this same program. A real parent is always older.
    /// </summary>
    public ProgramItem? Parent(ProgramItem program) =>
        program.Parent != program.Id && _all.TryGetValue(program.Parent, out var parent) && (parent.Started == 0 || program.Started == 0 || parent.Started <= program.Started) ? parent : null;

    /// <summary>The program itself, what started it, what started that, and so on.</summary>
    public IEnumerable<ProgramItem> Line(int id)
    {
        var program = _all.GetValueOrDefault(id);
        for (var i = 0; i < Deepest && program is not null; i++, program = Parent(program)) yield return program;
    }

    /// <summary>The program to record for an app, together with everything it started, or 0. Never includes the game.</summary>
    /// <param name="sounding">Programs that play sound. Those playing right now come first.</param>
    public int FindSound(string name, int game, IReadOnlyList<int> sounding)
    {
        var line = Line(game).Select(p => p.Id).ToHashSet();
        var choices = new List<int>();
        foreach (var root in _all.Values.Where(p => Same(p.Name, name) && !(Parent(p) is { } parent && Same(parent.Name, name)))) Collect(root.Id, 0);
        foreach (var id in sounding)
            foreach (var program in Line(id))
                if (choices.Contains(program.Id)) return program.Id;
        return choices.FirstOrDefault();

        // A launcher such as Steam started the game, so recording all of it would record the game twice. Then only its other parts count.
        void Collect(int id, int depth)
        {
            if (id == game || depth > Deepest) return;
            if (line.Contains(id)) { foreach (var child in _children[id]) Collect(child.Id, depth + 1); }
            else if (Line(id).All(p => p.Id != game)) choices.Add(id);
        }
    }

    public static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
