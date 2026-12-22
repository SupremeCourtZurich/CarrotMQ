using CarrotMQ.Core.Telemetry;

namespace CarrotMQ.Core.Test.Telemetry;

[TestClass]
public sealed class W3CBaggageTest
{
    [TestMethod]
    public void Serialize_percent_encodes_values_and_round_trips()
    {
        // Arrange
        var entries = new[] { Entry("tenant", "zh court"), Entry("path", "a,b;c=d%") };

        // Act
        var header = W3CBaggage.Serialize(entries);
        var parsed = W3CBaggage.Parse(header);

        // Assert
        Assert.AreEqual("tenant=zh%20court,path=a%2Cb%3Bc%3Dd%25", header);
        CollectionAssert.AreEqual(new[] { Entry2("tenant", "zh court"), Entry2("path", "a,b;c=d%") }, parsed.ToArray());
    }

    [TestMethod]
    public void Serialize_skips_invalid_keys_and_null_values()
    {
        // Arrange
        var entries = new[] { Entry("bad key", "x"), Entry("empty", null), Entry("ok", "1") };

        // Act
        var header = W3CBaggage.Serialize(entries);

        // Assert
        Assert.AreEqual("ok=1", header);
    }

    [TestMethod]
    public void Serialize_skips_a_value_with_an_unpaired_surrogate()
    {
        // Arrange
        var entries = new[] { Entry("user", "a\uD800"), Entry("ok", "1") };

        // Act
        var header = W3CBaggage.Serialize(entries);

        // Assert
        Assert.AreEqual("ok=1", header);
    }

    [TestMethod]
    public void Serialize_returns_null_without_entries()
    {
        // Act
        var header = W3CBaggage.Serialize([]);

        // Assert
        Assert.IsNull(header);
    }

    [TestMethod]
    public void Serialize_drops_entries_beyond_the_length_limit()
    {
        // Arrange
        var large = new string('x', W3CBaggage.MaxLength - 10);
        var entries = new[] { Entry("a", large), Entry("b", large), Entry("c", "1") };

        // Act
        var header = W3CBaggage.Serialize(entries);

        // Assert
        Assert.IsNotNull(header);
        Assert.IsLessThanOrEqualTo(W3CBaggage.MaxLength, header.Length);
        Assert.IsTrue(header.StartsWith("a=", StringComparison.Ordinal));
        Assert.IsTrue(header.EndsWith(",c=1", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Parse_trims_whitespace_and_drops_properties_and_invalid_members()
    {
        // Act
        var parsed = W3CBaggage.Parse(" a = 1 ;prop=x, novalue ,=2, b c=3,d=4 ");

        // Assert
        CollectionAssert.AreEqual(new[] { Entry2("a", "1"), Entry2("d", "4") }, parsed.ToArray());
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void Parse_returns_no_entries_for_an_empty_header(string? header)
    {
        // Act
        var parsed = W3CBaggage.Parse(header);

        // Assert
        Assert.IsEmpty(parsed);
    }

    [TestMethod]
    public void Parse_rejects_a_header_longer_than_the_limit()
    {
        // Arrange
        var header = "a=" + new string('x', W3CBaggage.MaxLength);

        // Act
        var parsed = W3CBaggage.Parse(header);

        // Assert
        Assert.IsEmpty(parsed);
    }

    [TestMethod]
    public void Parse_stops_at_the_entry_limit()
    {
        // Arrange
        var header = string.Join(",", Enumerable.Range(0, W3CBaggage.MaxEntries + 20).Select(i => $"k{i}=v"));

        // Act
        var parsed = W3CBaggage.Parse(header);

        // Assert
        Assert.HasCount(W3CBaggage.MaxEntries, parsed);
    }

    private static KeyValuePair<string, string?> Entry(string key, string? value) => new(key, value);

    private static KeyValuePair<string, string> Entry2(string key, string value) => new(key, value);
}
