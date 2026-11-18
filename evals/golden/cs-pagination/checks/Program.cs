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
Check(TaskCode.Page(new[] { 1, 2, 3 }, 1, 2).SequenceEqual(new[] { 1, 2 }));
Check(TaskCode.Page(new[] { 1 }, int.MaxValue, int.MaxValue).Length == 0);
Throws<ArgumentOutOfRangeException>(() => TaskCode.Page(new[] { 1 }, 0, 1));
