using Employee.Api.Controllers;
using Employee.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Employee.Api.Tests;

public sealed class EmployeesControllerTests
{
    [Fact]
    public async Task Create_normalizes_email_and_get_by_id_returns_employee()
    {
        await using var db = CreateDatabase();
        var controller = new EmployeesController(db);

        var createResult = await controller.Create(
            new EmployeeRequest(" Ada ", "Lovelace", "ADA@example.com", " Engineering ", new DateOnly(2020, 1, 1)),
            CancellationToken.None);

        var created = Assert.IsType<CreatedAtRouteResult>(createResult.Result);
        var employee = Assert.IsType<Employee.Api.Models.Employee>(created.Value);
        Assert.Equal("GetEmployeeById", created.RouteName);
        Assert.Equal(employee.Id, Assert.IsType<int>(created.RouteValues!["id"]));
        Assert.Equal("ada@example.com", employee.Email);
        Assert.Equal("Engineering", employee.Department);

        var found = await controller.GetById(employee.Id, CancellationToken.None);
        var getResult = Assert.IsType<OkObjectResult>(found.Result);
        var retrieved = Assert.IsType<Employee.Api.Models.Employee>(getResult.Value);
        Assert.Equal(employee.Id, retrieved.Id);
        Assert.Equal(employee.Email, retrieved.Email);
    }

    [Fact]
    public async Task Create_rejects_an_existing_email()
    {
        await using var db = CreateDatabase();
        var controller = new EmployeesController(db);
        var request = new EmployeeRequest("Ada", "Lovelace", "ada@example.com", null, new DateOnly(2020, 1, 1));

        await controller.Create(request, CancellationToken.None);
        var duplicate = await controller.Create(request, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(duplicate.Result);
    }

    [Fact]
    public async Task Create_rejects_email_duplicates_with_different_casing()
    {
        await using var db = CreateDatabase();
        var controller = new EmployeesController(db);

        await controller.Create(
            new EmployeeRequest("Ada", "Lovelace", "ada@example.com", null, new DateOnly(2020, 1, 1)),
            CancellationToken.None);
        var duplicate = await controller.Create(
            new EmployeeRequest("Ada", "Byron", "ADA@example.com", null, new DateOnly(2020, 1, 1)),
            CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(duplicate.Result);
    }

    [Fact]
    public void Request_validation_metadata_is_attached_to_record_parameters()
    {
        var parameters = typeof(EmployeeRequest).GetConstructors().Single().GetParameters();

        foreach (var parameterName in new[]
                 {
                     nameof(EmployeeRequest.FirstName),
                     nameof(EmployeeRequest.LastName),
                     nameof(EmployeeRequest.Email),
                     nameof(EmployeeRequest.Department)
                 })
        {
            var parameter = parameters.Single(parameter => parameter.Name == parameterName);
            var property = typeof(EmployeeRequest).GetProperty(parameterName)!;

            Assert.Contains(parameter.GetCustomAttributes(inherit: false), attribute =>
                attribute is System.ComponentModel.DataAnnotations.ValidationAttribute);
            Assert.DoesNotContain(property.GetCustomAttributes(inherit: false), attribute =>
                attribute is System.ComponentModel.DataAnnotations.ValidationAttribute);
        }
    }

    [Fact]
    public async Task Delete_returns_not_found_for_missing_employee()
    {
        await using var db = CreateDatabase();
        var controller = new EmployeesController(db);

        var result = await controller.Delete(404, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    private static EmployeeDbContext CreateDatabase() =>
        new(new DbContextOptionsBuilder<EmployeeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
}
