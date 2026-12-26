using Caxadia.Application.Media;
using Jagveer.Platform.Runtime.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace Caxadia.Tests.Media;

// Storage and Media settings, and App:SigningSecret: validated at startup.
public sealed class MediaSettingsTests
{
    [Theory]
    [InlineData("Media:MaxImagesPerPost", "0", "Media:MaxImagesPerPost")]
    [InlineData("Media:MaxImageBytes", "20971520", "Media:MaxImageBytes")]
    [InlineData("Media:MaxDimension", "10", "Media:MaxDimension")]
    [InlineData("Media:MaxSourcePixels", "0", "Media:MaxSourcePixels")]
    [InlineData("Media:UnattachedHours", "-1", "Media:UnattachedHours")]
    [InlineData("Media:SignedUrlMinutes", "1441", "Media:SignedUrlMinutes")]
    [InlineData("Storage:MaxFileBytes", "0", "Storage:MaxFileBytes")]
    [InlineData("Storage:Provider", "s3", "Storage:S3:Bucket")]
    [InlineData("App:SigningSecret", "too-short", "App:SigningSecret")]
    [InlineData("App:SigningSecret", "", "App:SigningSecret")]
    public void UnusableMediaSettingsRefuseStartup(string key, string value, string named)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development"); b.UseSetting("Database:Migrate", "skip");
            foreach (var (setting, required) in TestApps.Required) b.UseSetting(setting, required);
            b.UseSetting("ConnectionStrings:Database", "Host=127.0.0.1;Port=1;Database=none");
            b.UseSetting(key, value);
        });
        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains(named, error.Message);
    }

    [Fact]
    public void AnImageCanBeNoLargerThanAFile()
    {
        var media = new MediaOptionsValidator(Options.Create(new StorageOptions { MaxFileBytes = 1024 }));
        Assert.False(media.Validate(null, new MediaOptions()).Succeeded, "the default 8 MiB is over a 1 KiB storage cap");
        Assert.True(media.Validate(null, new MediaOptions { MaxImageBytes = 1024 }).Succeeded);
    }
}
