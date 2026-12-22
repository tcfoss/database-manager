namespace TcfOss.DatabaseManager.Core.Tests;

public class TestStringWriter(Action<string> finalize) : StringWriter
{
    public override void Flush()
    {
        base.Flush();
        finalize(ToString());
    }

    public override async Task FlushAsync()
    {
        await base.FlushAsync();
        finalize(ToString());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            finalize(ToString());
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        finalize(ToString());
        await base.DisposeAsync();
    }
}
