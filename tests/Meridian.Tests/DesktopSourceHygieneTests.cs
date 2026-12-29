using System.Text.RegularExpressions;
using Meridian.Core.Models;
using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

/// <summary>
/// Guards against the compile errors that broke the v0.1.7 CI build. The WPF SDK drops the implicit System.IO and
/// System.Net.Http usings, and the Desktop project cannot be compiled by the Core test job, so these checks read the sources.
/// </summary>
public class DesktopSourceHygieneTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "Directory.Build.props")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (Directory.Build.props) not found.");
    }

    [Fact]
    public void Loaded_source_and_session_use_the_core_TabularData_type()
    {
        Assert.Equal(typeof(TabularData), typeof(LoadedSource).GetProperty(nameof(LoadedSource.Table))!.PropertyType);
        Assert.Equal(typeof(TabularData), typeof(CardDataSession).GetProperty(nameof(CardDataSession.Table))!.PropertyType);
    }

    [Fact]
    public void CardDataViewModel_imports_the_namespace_of_TabularData()
    {
        var text = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "src", "Meridian.Desktop", "ViewModels", "CardDataViewModel.cs"));
        Assert.Contains($"using {typeof(TabularData).Namespace};", text);
    }

    [Theory]
    [InlineData("System.IO", @"\b(Path\.[A-Z]\w*|File\.[A-Z]\w*|Directory\.[A-Z]\w*)\(")]
    [InlineData("System.Net.Http", @"\b(HttpClient|HttpMethod|HttpResponseMessage)\b")]
    public void Desktop_files_can_resolve_the_namespaces_the_WPF_sdk_does_not_import(string ns, string usagePattern)
    {
        var root = RepoRoot();
        var csproj = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "src", "Meridian.Desktop", "Meridian.Desktop.csproj"));
        if (csproj.Contains($"<Using Include=\"{ns}\"")) return; // restored for every file by the project

        var missing = new List<string>();
        foreach (var file in System.IO.Directory.EnumerateFiles(System.IO.Path.Combine(root, "src", "Meridian.Desktop"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{System.IO.Path.DirectorySeparatorChar}obj{System.IO.Path.DirectorySeparatorChar}")) continue;
            var text = System.IO.File.ReadAllText(file);
            var code = Regex.Replace(text, @"//.*|""(?:\\.|[^""\\])*""", string.Empty);
            if (Regex.IsMatch(code, usagePattern) && !Regex.IsMatch(text, $@"^using {Regex.Escape(ns)};", RegexOptions.Multiline))
                missing.Add(System.IO.Path.GetRelativePath(root, file));
        }
        Assert.True(missing.Count == 0, $"Missing 'using {ns};' in: {string.Join(", ", missing)}");
    }
}
