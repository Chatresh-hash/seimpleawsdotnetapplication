using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Employee.Api.Data;

public sealed class EmployeeDbContextFactory : IDesignTimeDbContextFactory<EmployeeDbContext>
{
    public EmployeeDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<EmployeeDbContext>()
            .UseNpgsql("Host=localhost;Database=employees;Username=employee_admin;Password=design-time-only")
            .Options;
        return new EmployeeDbContext(options);
    }
}
