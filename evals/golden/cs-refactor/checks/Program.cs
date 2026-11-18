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
Check(TaskCode.ForDisplay(" Ab ") == "Ab");
Check(TaskCode.ForSearch(null) == "");
var src = File.ReadAllText(
    Path.Combine(Environment.GetEnvironmentVariable("EVAL_WORKSPACE")!, "src/TaskCode.cs")
);
Check(System.Text.RegularExpressions.Regex.Matches(src, @"\.Trim\(").Count == 1);
Check(src.Contains("Normalize(value)"));
