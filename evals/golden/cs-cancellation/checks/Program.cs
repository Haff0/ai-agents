static void Check(bool ok)
{
    if (!ok)
        throw new Exception("behavior mismatch");
}
static void Throws<T>(Action action)
    where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }
    throw new Exception("expected exception");
}
Check(await TaskCode.RunAsync(CancellationToken.None) == 42);
using var cts = new CancellationTokenSource();
cts.Cancel();
try
{
    await TaskCode.RunAsync(cts.Token);
    throw new Exception("ignored cancellation");
}
catch (OperationCanceledException) { }
