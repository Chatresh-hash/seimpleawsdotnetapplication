namespace Employee.Api.Models;

public sealed class Employee
{
    public int Id { get; set; }
    public required string FirstName { get; set; }
    public required string LastName { get; set; }
    public required string Email { get; set; }
    public string? Department { get; set; }
    public DateOnly HireDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
