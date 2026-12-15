using RestaurantFeedback.Api.Services;

namespace RestaurantFeedback.Api.Tests;

/// <summary>The files of the two-minute tour under Help are served as what they are.</summary>
public class StaticFilesTests
{
    [Theory]
    [InlineData("assets/how-it-works-abc123.mp4", "video/mp4")]
    [InlineData("assets/how-it-works-abc123.vtt", "text/vtt")]
    [InlineData("assets/how-it-works-abc123.jpg", "image/jpeg")]
    public void The_tour_and_its_captions_have_a_type_the_site_will_serve(string file, string expected)
    {
        // A file whose kind the site does not know is answered "not found": the captions were, before this.
        Assert.True(CachePolicy.FileTypes().TryGetContentType(file, out var type));
        Assert.Equal(expected, type);
        Assert.Same(CachePolicy.StaticFiles().ContentTypeProvider!.GetType(), CachePolicy.FileTypes().GetType());
    }
}
