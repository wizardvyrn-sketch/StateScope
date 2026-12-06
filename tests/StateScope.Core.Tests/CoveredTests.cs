using StateScope.Core.Definitions;

namespace StateScope.Core.Tests;

/// <summary>1.25A(G-13): 覆われて押せない要素の属性 covered は Web の端末だけ。</summary>
public class CoveredTests
{
    [Fact]
    public void Covered_is_refused_on_uia_terminals_and_allowed_on_web()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Terminals["admin"].States["Ready"].Expect["btnCallNext.covered"] = ExpectValue.Exactly("false");
        d.Model.Terminals["reception"].States["Home"].Expect["btnNew.covered"] = ExpectValue.Exactly("false");
        d.Model.Terminals["reception"].Forbidden.Add(new ForbiddenDef { Expect = new() { ["btnNew.covered"] = ExpectValue.Exactly("true") } });
        var errors = d.Validate();
        Assert.DoesNotContain(errors, e => e.Contains("admin") && e.Contains("covered"));
        Assert.Contains(errors, e => e.Contains("model: reception.Home: btnNew.covered: covered is read only on web terminals ('reception' is uia)"));
        Assert.Contains(errors, e => e.Contains("model: reception: forbidden: btnNew.covered: covered is read only on web terminals"));
    }
}
