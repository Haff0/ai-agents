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
Check(TaskCode.Validate("ok", 1).Length == 0);
Check(TaskCode.Validate(" ", 0).SequenceEqual(new[] { "title", "priority" }));
Check(TaskCode.Validate(new string('a', 81), 3).SequenceEqual(new[] { "title" }));
Check(TaskCode.Validate("ok", 6).SequenceEqual(new[] { "priority" }));
