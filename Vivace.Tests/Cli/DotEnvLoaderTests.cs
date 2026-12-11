using Vivace.Cli;

namespace Vivace.Tests.Cli;

public class DotEnvLoaderTests
{
    [Fact]
    public void SetsOnlyTheVariablesThatAreNotSetYet()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vivace-dotenv-{Guid.NewGuid():N}.env");
        File.WriteAllText(path, "KAPPA=dummy-new\nLAMBDA=dummy-new\n");
        var env = new Dictionary<string, string?>(StringComparer.Ordinal) { ["LAMBDA"] = "dummy-existing" };
        var set = new List<string>();
        try
        {
            DotEnvLoader.Load(path, name => env.GetValueOrDefault(name), (name, value) => { env[name] = value; set.Add(name); });
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Equal(["KAPPA"], set);
        Assert.Equal("dummy-new", env["KAPPA"]);
        Assert.Equal("dummy-existing", env["LAMBDA"]);
    }

    [Fact]
    public void DoesNothingWhenTheFileIsMissing()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vivace-dotenv-{Guid.NewGuid():N}.env");
        var set = new List<string>();

        DotEnvLoader.Load(path, _ => null, (name, _) => set.Add(name));

        Assert.Empty(set);
    }
}
