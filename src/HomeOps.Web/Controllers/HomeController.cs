using Microsoft.AspNetCore.Mvc;

namespace HomeOps.Web.Controllers;

[Route("")]
public sealed class HomeController : Controller
{
    [HttpGet("")]
    public IActionResult Index() => View();
}
