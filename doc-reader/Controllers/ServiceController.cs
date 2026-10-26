using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace doc_reader.Api.Controllers;

[ApiController, AllowAnonymous]
public sealed class ServiceController : ControllerBase
{
    [HttpGet("/")]
    public IActionResult Get() => Ok(new
    {
        service = "doc-reader",
        endpoints = new[] { "POST /query", "GET /api/chats", "POST /api/chats" }
    });
}
