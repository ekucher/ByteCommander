namespace ByteCommander.Services;

/// <summary>Що робити з файлами, скинутими на каталог.</summary>
public enum DropAction { None, Copy, Move }

/// <summary>Політика скидання файлів: яку дію обрати за шляхами, клавішами-модифікаторами та дозволами джерела.</summary>
public static class DropPolicy
{
    /// <summary>
    /// Shift — переміщення, Ctrl — копіювання, без клавіш: той самий том — переміщення, інакше копіювання (як у Провіднику).
    /// Скидання файлу на себе чи в його підкаталог, а також переміщення в той самий каталог — <see cref="DropAction.None"/>.
    /// Якщо джерело не дозволяє обрану дію, пробуємо копіювання, а якщо й його не дозволено — <see cref="DropAction.None"/>.
    /// </summary>
    public static DropAction Choose(IReadOnlyList<string> files, string target, bool shift, bool ctrl, bool allowCopy, bool allowMove)
    {
        bool move;
        if (shift) move = true;
        else if (ctrl) move = false;
        else move = ExactPath.SameVolume(files[0], target); // як у Провіднику: той самий диск — переміщення

        foreach (var f in files)
        {
            if (ExactPath.PathEquals(f, target) || ExactPath.IsSubPathOf(target, f)) return DropAction.None;
            if (move && ExactPath.PathEquals(Path.GetDirectoryName(f) ?? "", target)) return DropAction.None;
        }

        var action = move ? DropAction.Move : DropAction.Copy;
        if (!(move ? allowMove : allowCopy))
            action = allowCopy ? DropAction.Copy : DropAction.None;
        return action;
    }
}
