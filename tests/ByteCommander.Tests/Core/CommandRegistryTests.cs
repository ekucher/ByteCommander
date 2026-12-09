using ByteCommander.Core.Commands;

namespace ByteCommander.Tests.Core;

public sealed class CommandRegistryTests
{
    enum K { F5, F6, CtrlN, CtrlT }

    static readonly Action Noop = () => { };

    [Fact]
    public void Add_DuplicateId_Throws_AndRegistryUnchanged()
    {
        var r = new CommandRegistry<K>();
        r.Add("file.copy", "Копіювати", "g", Noop, null, K.F5);

        var ex = Assert.Throws<InvalidOperationException>(() => r.Add("file.copy", "Інша", "g", Noop, null, K.F6));

        Assert.Contains("file.copy", ex.Message);
        Assert.Single(r.All);
        Assert.False(r.TryGetByKey(K.F6, out _));
    }

    [Fact]
    public void Add_DuplicateKey_Throws_AndRegistryUnchanged()
    {
        var r = new CommandRegistry<K>();
        r.Add("file.copy", "Копіювати", "g", Noop, null, K.F5);

        var ex = Assert.Throws<InvalidOperationException>(() => r.Add("file.move", "Перемістити", "g", Noop, null, K.F6, K.F5));

        Assert.Contains("Копіювати", ex.Message);
        Assert.Single(r.All);
        Assert.False(r.TryGetByKey(K.F6, out _));
        Assert.Throws<KeyNotFoundException>(() => r.Get("file.move"));
    }

    [Fact]
    public void Add_DuplicateKey_MessageMatchesLegacyFormat()
    {
        var r = new CommandRegistry<K>();
        r.Add("file.copy", "Копіювати", "g", Noop, null, K.F5);

        var ex = Assert.Throws<InvalidOperationException>(() => r.Add("file.move", "Перемістити", "g", Noop, null, K.F5));

        Assert.Equal("Комбінацію F5 призначено двічі: «Копіювати» і «Перемістити».", ex.Message);
    }

    [Fact]
    public void Keys_AreIndependentFromSourceArray_AndNotCastableToArray()
    {
        var source = new[] { K.CtrlT, K.CtrlN };
        var r = new CommandRegistry<K>();
        var added = r.Add("panel.tab.new", "Нова вкладка", "g", Noop, null, source);

        source[0] = K.F6;

        Assert.Equal(new[] { K.CtrlT, K.CtrlN }, added.Keys);
        Assert.False(added.Keys is K[]);
        Assert.True(r.TryGetByKey(K.CtrlT, out _));
        Assert.False(r.TryGetByKey(K.F6, out _));
    }

    [Fact]
    public void Add_SameKeyTwiceInOneCommand_Throws()
    {
        var r = new CommandRegistry<K>();
        Assert.Throws<InvalidOperationException>(() => r.Add("a", "A", "g", Noop, null, K.F5, K.F5));
        Assert.Empty(r.All);
    }

    [Fact]
    public void Add_EmptyId_Throws()
    {
        var r = new CommandRegistry<K>();
        Assert.Throws<ArgumentException>(() => r.Add(" ", "A", "g", Noop, null));
    }

    [Fact]
    public void All_PreservesRegistrationOrder()
    {
        var r = new CommandRegistry<K>();
        r.Add("c", "C", "g", Noop, null, K.CtrlT);
        r.Add("a", "A", "g", Noop, null, K.F5);
        r.Add("b", "B", "g", Noop, null);

        Assert.Equal(new[] { "c", "a", "b" }, r.All.Select(c => c.Id));
    }

    [Fact]
    public void TryGetByKey_FindsOwner_AndRejectsUnknown()
    {
        var r = new CommandRegistry<K>();
        var added = r.Add("file.copy", "Копіювати", "g", Noop, null, K.F5);

        Assert.True(r.TryGetByKey(K.F5, out var found));
        Assert.Same(added, found);
        Assert.False(r.TryGetByKey(K.CtrlN, out _));
    }

    [Fact]
    public void Get_ReturnsCommand_UnknownIdThrowsKeyNotFound()
    {
        var r = new CommandRegistry<K>();
        var added = r.Add("file.copy", "Копіювати", "g", Noop, null, K.F5);

        Assert.Same(added, r.Get("file.copy"));
        var ex = Assert.Throws<KeyNotFoundException>(() => r.Get("nope"));
        Assert.Contains("nope", ex.Message);
    }

    [Fact]
    public void Add_MultipleKeys_AllResolveToSameCommand_FirstKeyIsKeys0()
    {
        var r = new CommandRegistry<K>();
        var added = r.Add("panel.tab.new", "Нова вкладка", "g", Noop, "Insert", K.CtrlT, K.CtrlN);

        Assert.Equal(K.CtrlT, added.Keys[0]);
        Assert.Equal(new[] { K.CtrlT, K.CtrlN }, added.Keys);
        Assert.Equal("Insert", added.PanelKeys);
        Assert.True(r.TryGetByKey(K.CtrlN, out var viaSecond));
        Assert.Same(added, viaSecond);
    }

    [Fact]
    public void Add_NoKeys_CommandRegisteredWithoutHotkey()
    {
        var ran = 0;
        var r = new CommandRegistry<K>();
        var added = r.Add("view.palette", "Палітра", "g", () => ran++, null);

        Assert.Empty(added.Keys);
        Assert.Null(added.PanelKeys);
        r.Get("view.palette").Run();
        Assert.Equal(1, ran);
    }
}
