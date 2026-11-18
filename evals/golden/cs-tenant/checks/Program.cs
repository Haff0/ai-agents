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
var rows = new[] { ("a", 1), ("A", 2), ("b", 3) };
Check(TaskCode.Visible(rows, "a").SequenceEqual(new[] { 1 }));
Check(TaskCode.Visible(rows, null).Length == 0);
Check(TaskCode.Visible(rows, "").Length == 0);
