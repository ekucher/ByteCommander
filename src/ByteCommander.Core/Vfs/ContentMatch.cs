namespace ByteCommander.Core.Vfs;

/// <summary>
/// Приймає завантаження й одразу звіряє його з іншим файлом, нічого не зберігаючи. Після першої відмінності решта не
/// потрібна, але невеликий залишок дешевше дочитати, ніж рвати заради нього з’єднання.
/// </summary>
/// <param name="stop">Спиняє завантаження: після відмови запису бібліотека ще чекала б на решту файлу.</param>
sealed class ContentMatch(Stream other, Action<int> count, CancellationTokenSource stop) : Stream
{
    const int WorthReading = 1 << 20;

    readonly byte[] buffer = new byte[1 << 16];
    bool different;

    /// <summary>Чому звірити не вдалося; бібліотека могла прийняти таку помилку за завершення.</summary>
    public Exception? Failure { get; private set; }
    /// <summary>Завантаження спинено: відповідь уже відома, а в з’єднанні лишилося недочитане.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Лише після завантаження.</summary>
    public bool IsSame => !different && other.ReadByte() < 0;

    public override void Write(byte[] data, int offset, int length) => Write(data.AsSpan(offset, length));

    public override void Write(ReadOnlySpan<byte> data)
    {
        count(data.Length);
        try
        {
            while (!different && data.Length > 0)
            {
                int n = Math.Min(buffer.Length, data.Length);
                int read = other.ReadAtLeast(buffer.AsSpan(0, n), n, throwOnEndOfStream: false);
                different = !data[..n].SequenceEqual(buffer.AsSpan(0, read));
                data = data[n..];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Failure = ex;
        }
        if (Failure == null && !(different && other.Length - other.Position > WorthReading)) return;
        Stopped = true;
        stop.Cancel();
        throw new IOException("Далі читати нема потреби.");
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
