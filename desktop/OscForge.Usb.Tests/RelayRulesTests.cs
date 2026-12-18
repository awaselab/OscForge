using Xunit;

namespace Oscforge.Usb.Tests;

public sealed class RelayRulesTests
{
    private static OscBundle Bundle(string address, params OscParam[] values)
    {
        var bundle = new OscBundle { Address = address };
        bundle.Params.Add(values);
        return bundle;
    }

    [Fact]
    public void UnmatchedAddressesPassThroughUnchanged()
    {
        var input = Bundle("/other", new OscParam { ValStr = "x" });
        var rules = RelayRuleSet.Create([new RelayRule { Address = "/a", Drop = true }]);
        Assert.Same(input, rules.Apply(input));
        Assert.Null(rules.Apply(Bundle("/a", new OscParam { ValInt = 1 })));
    }

    [Fact]
    public void ScaleClampsAndConvertsTypes()
    {
        var rules = RelayRuleSet.Create(
        [
            new RelayRule
            {
                Address = "/knob", OutputAddress = "/avatar/parameters/Knob",
                Scale = true, InMin = 0, InMax = 4095, OutMin = -1, OutMax = 1, OutputType = RelayOutputType.Float
            },
            new RelayRule { Address = "/rev", Scale = true, InMin = 0, InMax = 10, OutMin = 100, OutMax = 0 },
            new RelayRule { Address = "/button", OutputType = RelayOutputType.Bool, Invert = true },
            new RelayRule { Address = "/flag", OutputType = RelayOutputType.Int }
        ]);

        var knob = rules.Apply(Bundle("/knob", new OscParam { ValInt = 4095 }, new OscParam { ValInt = 9000 },
            new OscParam { ValFloat = 0 }, new OscParam { ValStr = "s" }))!;
        Assert.Equal("/avatar/parameters/Knob", knob.Address);
        Assert.Equal([1f, 1f, -1f], knob.Params.Take(3).Select(p => p.ValFloat));
        Assert.Equal("s", knob.Params[3].ValStr);

        // Keep preserves the incoming int type; reversed output limits are clamped correctly.
        Assert.Equal([75, 0, 100], new[] { 2.5f, 20f, -5f }
            .Select(v => rules.Apply(Bundle("/rev", new OscParam { ValFloat = v }))!.Params[0])
            .Select(p => (int)p.ValFloat));
        Assert.Equal(30, rules.Apply(Bundle("/rev", new OscParam { ValInt = 7 }))!.Params[0].ValInt);

        Assert.False(rules.Apply(Bundle("/button", new OscParam { ValInt = 1 }))!.Params[0].ValBool);
        Assert.True(rules.Apply(Bundle("/button", new OscParam { ValInt = 0 }))!.Params[0].ValBool);
        Assert.Equal(1, rules.Apply(Bundle("/flag", new OscParam { ValBool = true }))!.Params[0].ValInt);
    }

    [Theory]
    [InlineData("a", "", false, 0, 1, "start with '/'")]
    [InlineData("/a b", "", false, 0, 1, "spaces")]
    [InlineData("/a", "/b*", false, 0, 1, "Output address")]
    [InlineData("/a", "", true, 2, 2, "must differ")]
    [InlineData("/a", "", true, 0, float.NaN, "finite")]
    public void InvalidRulesAreRejected(string address, string output, bool scale, float inMin, float inMax, string error)
    {
        var rule = new RelayRule { Address = address, OutputAddress = output, Scale = scale, InMin = inMin, InMax = inMax };
        Assert.Contains(error, RelayRuleSet.Validate(rule, []));
        Assert.Throws<InvalidDataException>(() => RelayRuleSet.Create([rule]));
        Assert.Contains("already", RelayRuleSet.Validate(new RelayRule { Address = "/a" }, [new RelayRule { Address = "/a" }]));
    }

    [Fact]
    public void RulesRoundTripThroughJson()
    {
        var rules = new List<RelayRule>
        {
            new() { Address = "/a", OutputAddress = "/b", Scale = true, InMax = 4095, OutputType = RelayOutputType.Float },
            new() { Address = "/c", Drop = true }
        };
        var json = RelayRuleSet.Serialize(rules);
        Assert.Contains("\"output_type\": \"Float\"", json);
        var loaded = RelayRuleSet.Deserialize(json);
        Assert.Equal(4095, loaded[0].InMax);
        Assert.Equal("/b", loaded[0].OutputAddress);
        Assert.True(loaded[1].Drop);
        Assert.Throws<InvalidDataException>(() => RelayRuleSet.Deserialize("{\"format_version\":2,\"rules\":[]}"));
        Assert.Throws<InvalidDataException>(() => RelayRuleSet.Deserialize("{\"format_version\":1,\"rules\":[{\"address\":\"x\"}]}"));
        Assert.Throws<InvalidDataException>(() => RelayRuleSet.Deserialize("not json"));
        Assert.Throws<InvalidDataException>(() => RelayRuleSet.Deserialize("{\"format_version\":1,\"rules\":[null]}"));
    }
}
