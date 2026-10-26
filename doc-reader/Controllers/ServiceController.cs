using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using doc_reader.Application.DTO.Diagnostics;

namespace doc_reader.Api.Controllers;

[ApiController, AllowAnonymous]
public sealed class ServiceController : ControllerBase
{
    [HttpGet("/")]
    [EndpointSummary("Информация о сервере")]
    public ActionResult<ServiceInfoResponse> Get() => Ok(new ServiceInfoResponse(
        "doc-reader", ["POST /query", "GET /api/chats", "POST /api/chats"]));
}
