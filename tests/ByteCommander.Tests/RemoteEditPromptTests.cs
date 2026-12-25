using ByteCommander.Dialogs;

namespace ByteCommander.Tests;

/// <summary>Запит після редагування файлу сервера: правки видаляє лише явна кнопка. Вікна не показуємо.</summary>
public sealed class RemoteEditPromptTests
{
    [Fact]
    public void Closing_the_prompt_keeps_the_copy()
        => Assert.Equal(RemoteEditOutcome.Keep, RemoteEditPrompt.ToOutcome(RemoteEditPrompt.Cancel));

    [Fact]
    public void Default_button_uploads()
        => Assert.Equal(RemoteEditOutcome.Upload, RemoteEditPrompt.ToOutcome(RemoteEditPrompt.DefaultButton));

    [Fact]
    public void Only_the_discard_button_discards()
    {
        var discarding = Enumerable.Range(-1, 5).Where(i => RemoteEditPrompt.ToOutcome(i) == RemoteEditOutcome.Discard);
        Assert.Equal("Відкинути зміни", RemoteEditPrompt.Buttons[Assert.Single(discarding)]);
    }
}
