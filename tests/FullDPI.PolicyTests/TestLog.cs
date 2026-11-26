namespace FullDPI.Services;

internal static class SystemPolicy
{
    public static void Log(string message) => Console.WriteLine("DIAGNOSTIC: " + message);
}
