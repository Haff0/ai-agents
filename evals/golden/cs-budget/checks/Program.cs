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
Check(TaskCode.Reserve(1, 2, 3, 6));
Check(!TaskCode.Reserve(1, 2, 4, 6));
Check(!TaskCode.Reserve(decimal.MaxValue, 1, 1, decimal.MaxValue));
Throws<ArgumentOutOfRangeException>(() => TaskCode.Reserve(0, 0, -1, 5));
