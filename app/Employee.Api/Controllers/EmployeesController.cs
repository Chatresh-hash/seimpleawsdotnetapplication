using Employee.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using EmployeeModel = Employee.Api.Models.Employee;

namespace Employee.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class EmployeesController(EmployeeDbContext db) : ControllerBase
{
    private const string GetByIdRouteName = "GetEmployeeById";

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<EmployeeModel>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<EmployeeModel>>> GetAll(CancellationToken cancellationToken) =>
        Ok(await db.Employees.AsNoTracking().OrderBy(e => e.Id).ToListAsync(cancellationToken));

    [HttpGet("{id:int}", Name = GetByIdRouteName)]
    [ProducesResponseType(typeof(EmployeeModel), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EmployeeModel>> GetById(int id, CancellationToken cancellationToken)
    {
        var employee = await db.Employees.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        return employee is null ? NotFound() : Ok(employee);
    }

    [HttpPost]
    [ProducesResponseType(typeof(EmployeeModel), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EmployeeModel>> Create(EmployeeRequest request, CancellationToken cancellationToken)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Employees.AnyAsync(e => e.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An employee with this email already exists." });

        var employee = new EmployeeModel
        {
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Email = email,
            Department = request.Department?.Trim(),
            HireDate = request.HireDate,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Employees.Add(employee);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsEmailUniqueViolation(exception))
        {
            return Conflict(new ProblemDetails { Title = "An employee with this email already exists." });
        }
        return CreatedAtRoute(GetByIdRouteName, new { id = employee.Id }, employee);
    }

    [HttpPut("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(int id, EmployeeRequest request, CancellationToken cancellationToken)
    {
        var employee = await db.Employees.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (employee is null)
            return NotFound();

        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Employees.AnyAsync(e => e.Id != id && e.Email == email, cancellationToken))
            return Conflict(new ProblemDetails { Title = "An employee with this email already exists." });

        employee.FirstName = request.FirstName.Trim();
        employee.LastName = request.LastName.Trim();
        employee.Email = email;
        employee.Department = request.Department?.Trim();
        employee.HireDate = request.HireDate;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsEmailUniqueViolation(exception))
        {
            return Conflict(new ProblemDetails { Title = "An employee with this email already exists." });
        }
        return NoContent();
    }

    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        var employee = await db.Employees.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (employee is null)
            return NotFound();

        db.Employees.Remove(employee);
        await db.SaveChangesAsync(cancellationToken);
        return NoContent();
    }

    private static bool IsEmailUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_employees_email"
        };
}

public sealed record EmployeeRequest(
    [property: System.ComponentModel.DataAnnotations.Required]
    [property: System.ComponentModel.DataAnnotations.StringLength(100, MinimumLength = 1)]
    string FirstName,
    [property: System.ComponentModel.DataAnnotations.Required]
    [property: System.ComponentModel.DataAnnotations.StringLength(100, MinimumLength = 1)]
    string LastName,
    [property: System.ComponentModel.DataAnnotations.Required]
    [property: System.ComponentModel.DataAnnotations.EmailAddress]
    [property: System.ComponentModel.DataAnnotations.StringLength(320)]
    string Email,
    [property: System.ComponentModel.DataAnnotations.StringLength(100)]
    string? Department,
    DateOnly HireDate);
