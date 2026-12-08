namespace Homey.Connectors.Tests;

static class Fixtures
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "onehome", name));
}
