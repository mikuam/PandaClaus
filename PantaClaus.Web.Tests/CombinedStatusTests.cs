using PandaClaus.Web.Core;
using PandaClaus.Web.Pages;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Primitives;
using System.Reflection;

namespace PantaClaus.Web.Tests;

[TestClass]
public class CombinedStatusTests
{
    [TestMethod]
    public void PackedStatusNamesBothSteps()
    {
        Assert.AreEqual("Paczki sprawdzone i spakowane", StatusHelper.GetStatusDescription(LetterStatus.SPAKOWANE));
    }

    [TestMethod]
    public void CheckedStatusIsRemovedWithoutRenumberingRemainingStatuses()
    {
        Assert.IsFalse(Enum.TryParse<LetterStatus>("SPRAWDZONE", out _));
        Assert.AreEqual(5, (int)LetterStatus.SPAKOWANE);
        Assert.AreEqual(6, (int)LetterStatus.ZAADRESOWANE);
        Assert.IsTrue(Enum.IsDefined(LetterStatus.SPAKOWANE));
        Assert.IsFalse(Enum.IsDefined((LetterStatus)4));
    }

    [TestMethod]
    public void BlankOptionalPackageSizesDoNotReuseTheFirstPackageSize()
    {
        var context = new DefaultHttpContext();
        context.Request.Form = new FormCollection(new Dictionary<string, StringValues>
        {
            ["PackageSizes"] = new StringValues(["A", "", "None", "C"])
        });
        var page = new StatusUpdateModel(null!, null!, null!)
        {
            PageContext = new PageContext { HttpContext = context }
        };
        var getSizes = typeof(StatusUpdateModel).GetMethod("GetPackageSizes", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var sizes = (List<Gabaryt>)getSizes.Invoke(page, null)!;
        CollectionAssert.AreEqual(new List<Gabaryt> { Gabaryt.A, Gabaryt.C }, sizes);
    }
}
