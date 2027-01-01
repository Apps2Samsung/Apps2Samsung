using System;
using Apps2Samsung.Remote;

namespace Apps2Samsung.Tests.Remote;

/// <summary>
/// Live typing in direct mode sends the whole believed field each time. The text of an earlier field
/// used to stay in that belief, so the next field got it again in front of the new text (#1313). These
/// pin the buffer's rule and the TV events that end a field.
/// </summary>
public class LiveTextBufferTests
{
    private static string Type(LiveTextBuffer buffer, string text)
    {
        var last = buffer.Text;
        foreach (var character in text)
            last = buffer.Apply(character.ToString());
        return last;
    }

    [Fact]
    public void EachKeystrokeReturnsTheWholeText()
    {
        var buffer = new LiveTextBuffer();

        Assert.Equal("f", buffer.Apply("f"));
        Assert.Equal("fi", buffer.Apply("i"));
        Assert.Equal("fi", buffer.Text);
    }

    [Fact]
    public void BackspaceDropsTheLastCharacterAndIsHarmlessWhenEmpty()
    {
        var buffer = new LiveTextBuffer();
        Type(buffer, "ab");

        Assert.Equal("a", buffer.Apply(LiveTextBuffer.Backspace));
        Assert.Equal(string.Empty, buffer.Apply(LiveTextBuffer.Backspace));
        Assert.Equal(string.Empty, buffer.Apply(LiveTextBuffer.Backspace));
    }

    [Fact]
    public void EnterKeepsTheText()
    {
        // Enter can press a key on the TV's keyboard while the field stays open, so it must not forget.
        var buffer = new LiveTextBuffer();
        Type(buffer, "first");

        Assert.Equal("first", buffer.Apply(LiveTextBuffer.Enter));
        Assert.Equal("first!", buffer.Apply("!"));
    }

    [Fact]
    public void ResetForgetsTheEarlierField()
    {
        var buffer = new LiveTextBuffer();
        Type(buffer, "first");

        buffer.Reset();

        Assert.Equal("second", Type(buffer, "second"));
    }

    [Theory]
    [InlineData("ms.remote.imeEnd")]
    [InlineData("ms.remote.imeStart")]
    public void TheTvsKeyboardEventsEmptyABufferThatListens(string eventName)
    {
        // The wiring both heads use: the client's two events reset the buffer.
        var client = new SamsungRemoteClient("192.0.2.1");
        var buffer = new LiveTextBuffer();
        client.TextFieldOpened += buffer.Reset;
        client.TextFieldClosed += buffer.Reset;
        Type(buffer, "first");

        client.HandleMessage($$"""{"event":"{{eventName}}"}""");

        Assert.Equal("second", Type(buffer, "second"));
    }

    [Fact]
    public void ImeStartAndImeEndRaiseTheirOwnEvents()
    {
        var client = new SamsungRemoteClient("192.0.2.1");
        var opened = 0;
        var closed = 0;
        client.TextFieldOpened += () => opened++;
        client.TextFieldClosed += () => closed++;

        client.HandleMessage("""{"event":"ms.remote.imeStart"}""");
        Assert.Equal((1, 0), (opened, closed));

        client.HandleMessage("""{"event":"ms.remote.imeEnd","data":"ignored"}""");
        Assert.Equal((1, 1), (opened, closed));
    }

    [Theory]
    [InlineData("""{"event":"ms.remote.touchEnable"}""")]
    [InlineData("""{"event":"ed.installedApp.get","data":{}}""")]
    [InlineData("""{"data":"no event"}""")]
    [InlineData("not json")]
    public void OtherMessagesLeaveTheTextAlone(string message)
    {
        var client = new SamsungRemoteClient("192.0.2.1");
        var buffer = new LiveTextBuffer();
        client.TextFieldOpened += buffer.Reset;
        client.TextFieldClosed += buffer.Reset;
        Type(buffer, "first");

        client.HandleMessage(message);

        Assert.Equal("first", buffer.Text);
    }

    [Fact]
    public void AListenerThatThrowsDoesNotEscapeTheMessageHandler()
    {
        // HandleMessage runs on the receive loop; an exception leaving it would end the channel's reads.
        var client = new SamsungRemoteClient("192.0.2.1");
        client.TextFieldClosed += () => throw new InvalidOperationException("listener");

        var thrown = Record.Exception(() => client.HandleMessage("""{"event":"ms.remote.imeEnd"}"""));

        Assert.Null(thrown);
    }

    [Fact]
    public void AFieldThatOpensWithTextKeepsItWhenTypingGoesOn()
    {
        var buffer = new LiveTextBuffer();
        Type(buffer, "old");
        buffer.Reset();

        Assert.True(buffer.Adopt("jelly"));
        Assert.Equal("jellyf", buffer.Apply("f"));
    }

    [Fact]
    public void TheTvsWordIsIgnoredOnceAKeystrokeWentOut()
    {
        var buffer = new LiveTextBuffer();
        Type(buffer, "ab");

        // The echo of "a" arriving after "ab" was sent must not put the older text back.
        Assert.False(buffer.Adopt("a"));
        Assert.Equal("abc", buffer.Apply("c"));
    }

    [Fact]
    public void TheClientReadsTheFieldTextFromAnUpdateAndIgnoresWhatIsNotText()
    {
        var client = new SamsungRemoteClient("198.51.100.210");
        var seen = new System.Collections.Generic.List<string>();
        client.TextFieldChanged += seen.Add;

        client.HandleMessage("""{"event":"ms.remote.imeUpdate","data":"amVsbHk="}""");
        client.HandleMessage("""{"event":"ms.remote.imeUpdate","data":"not base64!"}""");
        client.HandleMessage("""{"event":"ms.remote.imeUpdate","data":{"text":"x"}}""");
        client.HandleMessage("""{"event":"ms.remote.imeUpdate"}""");

        Assert.Equal(new[] { "jelly" }, seen);
    }
}
