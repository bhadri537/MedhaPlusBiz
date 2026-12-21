using System.Security.Claims;
using MedhaPlus.Api.Auth;
using MedhaPlus.Api.Contracts;
using MedhaPlus.Core;
using MedhaPlus.Core.Data;
using MedhaPlus.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MedhaPlus.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(AppDbContext db, TokenService tokens) : ControllerBase
{
    private static readonly PasswordHasher<AppUser> Hasher = new();

    /// <summary>Exchange email and password for a JWT.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == req.Email.ToLower(), ct);
        if (user is null || !user.IsActive || Hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
            return Problem(statusCode: 401, title: "Invalid email or password");
        var (token, expires) = tokens.Create(user);
        return new LoginResponse(token, expires, UserDto.From(user));
    }

    [HttpGet("me")]
    [Authorize(Policy = Policies.Read)]
    public ActionResult<object> Me() => new
    {
        name = User.Identity?.Name,
        email = User.FindFirstValue(ClaimTypes.Email),
        role = User.FindFirstValue(ClaimTypes.Role),
        authType = User.Identity?.AuthenticationType,
    };
}

[ApiController]
[Route("api/users")]
[Authorize(Policy = Policies.Admin)]
public class UsersController(AppDbContext db) : ControllerBase
{
    private static readonly PasswordHasher<AppUser> Hasher = new();

    [HttpGet]
    public async Task<List<UserDto>> List(CancellationToken ct) =>
        (await db.Users.AsNoTracking().OrderBy(u => u.Email).ToListAsync(ct)).Select(UserDto.From).ToList();

    [HttpPost]
    public async Task<ActionResult<UserDto>> Create(CreateUserRequest req, CancellationToken ct)
    {
        if (!Roles.All.Contains(req.Role)) throw new ValidationException($"Role must be one of {string.Join(", ", Roles.All)}.");
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct)) throw new ConflictException("A user with this email already exists.");
        var user = new AppUser { Email = email, DisplayName = req.DisplayName, Role = req.Role };
        user.PasswordHash = Hasher.HashPassword(user, req.Password);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(List), UserDto.From(user));
    }

    [HttpPut("{id:guid}")]
    public async Task<UserDto> Update(Guid id, UpdateUserRequest req, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("User not found.");
        if (req.Role is not null && !Roles.All.Contains(req.Role)) throw new ValidationException("Unknown role.");
        user.DisplayName = req.DisplayName ?? user.DisplayName;
        user.Role = req.Role ?? user.Role;
        user.IsActive = req.IsActive ?? user.IsActive;
        if (!string.IsNullOrWhiteSpace(req.Password)) user.PasswordHash = Hasher.HashPassword(user, req.Password);
        await db.SaveChangesAsync(ct);
        return UserDto.From(user);
    }
}
