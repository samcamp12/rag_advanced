using FinancialRag.Application.Configuration;

namespace FinancialRag.Tests.Unit;

public class OptionsValidatorTests
{
    [Fact]
    public void Database_connection_string_is_required()
    {
        var result = new DatabaseOptionsValidator().Validate(null, new DatabaseOptions());

        Assert.True(result.Failed);
        Assert.Contains("ConnectionStrings__Postgres", result.FailureMessage);
    }

    [Fact]
    public void Database_connection_string_accepted()
    {
        Assert.True(new DatabaseOptionsValidator().Validate(null, new DatabaseOptions { ConnectionString = "Host=x" }).Succeeded);
    }

    [Fact]
    public void OpenAi_defaults_are_valid_without_api_key()
    {
        var options = new OpenAiOptions();

        Assert.True(new OpenAiOptionsValidator().Validate(null, options).Succeeded);
        Assert.False(options.IsConfigured);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(768)]
    [InlineData(2001)]
    public void OpenAi_embedding_dimensions_out_of_range_rejected(int dimensions)
    {
        var result = new OpenAiOptionsValidator().Validate(null, new OpenAiOptions { EmbeddingDimensions = dimensions });

        Assert.True(result.Failed);
    }
}
