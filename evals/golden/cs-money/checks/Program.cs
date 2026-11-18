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
Check(TaskCode.Round(1.005m) == 1.01m);
Check(TaskCode.Round(-1.005m) == -1.01m);
Check(TaskCode.Round(2.123m) == 2.12m);
