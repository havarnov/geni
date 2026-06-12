using System.IO;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.OpenApi;
using Xunit;

namespace Geni.Tests;

public class GeneratorTests
{
    [Theory]
    [InlineData("nullable_ref_type")]
    [InlineData("nullable_value_type")]
    [InlineData("circular_ref")]
    [InlineData("anonymous_type")]
    [InlineData("one_of")]
    [InlineData("one_of_order")]
    [InlineData("one_of_with_property")]
    public async Task TestModelGeneration(string testFileName)
    {
        var readResult = await OpenApiDocument.LoadAsync(File.OpenRead($"testfiles/{testFileName}.json"));
        Assert.NotNull(readResult.Document);
        var generator = new Generator(readResult.Document);
        var compilationUnitSyntax = generator.Generate();

        var source = compilationUnitSyntax
            .NormalizeWhitespace()
            .ToFullString();

        Assert.NotNull(source);
        Assert.Equal(
            await File.ReadAllTextAsync($"testfiles/{testFileName}.result"),
            source);
    }
}
