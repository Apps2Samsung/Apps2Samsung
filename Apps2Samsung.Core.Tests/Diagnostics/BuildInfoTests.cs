using Apps2Samsung.Diagnostics;
using Xunit;

namespace Apps2Samsung.Core.Tests.Diagnostics
{
    public class BuildInfoTests
    {
        [Fact]
        public void Marker_names_the_commit_and_its_date() =>
            Assert.Equal("02cb67e, 2026-12-29", BuildInfo.Format("02cb67e", "2026-12-29"));

        [Fact]
        public void Marker_is_the_commit_alone_without_a_date() =>
            Assert.Equal("02cb67e", BuildInfo.Format("02cb67e", ""));

        [Theory]
        [InlineData("", "")]
        [InlineData(null, null)]
        [InlineData("  ", "2026-12-29")]
        public void No_commit_means_no_marker(string? commit, string? date) =>
            Assert.Equal("", BuildInfo.Format(commit, date));

        [Fact]
        public void Version_carries_the_marker_in_brackets() =>
            Assert.Equal("v3.3.3-beta (02cb67e, 2026-12-29)", BuildInfo.WithMarker("v3.3.3-beta", "02cb67e, 2026-12-29"));

        [Fact]
        public void Version_is_untouched_without_a_marker() =>
            Assert.Equal("v3.3.3", BuildInfo.WithMarker("v3.3.3", ""));

        // The repository itself is never stamped: only the beta workflow's build tree is.
        [Fact]
        public void An_unstamped_build_has_no_marker()
        {
            Assert.Equal("", BuildInfo.Marker);
            Assert.Equal("v3.3.3", BuildInfo.WithMarker("v3.3.3"));
        }
    }
}
