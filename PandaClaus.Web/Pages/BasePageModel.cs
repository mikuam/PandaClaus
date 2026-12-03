using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace PandaClaus.Web.Pages;

public class BasePageModel : PageModel
{
    private const string AdminParameter = "adminCode";

    public bool IsAdmin => CheckIsAdmin();

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        SetAdminFromQuery();
        base.OnPageHandlerExecuting(context);
    }

    protected void SetAdminFromQuery()
    {
        var adminCode = HttpContext.RequestServices.GetService<IConfiguration>()?["AdminCode"];
        var isAdminFromQuery = !string.IsNullOrWhiteSpace(adminCode) &&
            Request.Query.ContainsKey(AdminParameter) && Request.Query[AdminParameter] == adminCode;
        if (isAdminFromQuery)
        {
            HttpContext.Session.SetString("IsAdmin", "true");
        }
    }

    protected bool CheckIsAdmin()
    {
        var isAdminValue = HttpContext.Session.GetString("IsAdmin");
        return isAdminValue is not null && isAdminValue == "true";
    }
}