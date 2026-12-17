using LoginCheck.Services;
using Microsoft.AspNetCore.Mvc;

namespace LoginCheck.Controllers;

[ApiController]
[Route("api/users")]
public sealed class UsersController(SampleUsers users) : ControllerBase
{
    [HttpGet("{name}")]
    public ActionResult<UserLookup> Get(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return BadRequest();
        // A reserved probe so a failed call can be shown. It is not a demo username.
        if (string.Equals(name, "fail", StringComparison.OrdinalIgnoreCase))
            return StatusCode(StatusCodes.Status500InternalServerError);
        return new UserLookup(users.Exists(name));
    }
}

public sealed record UserLookup(bool Exists);
