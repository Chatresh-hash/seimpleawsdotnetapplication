using Microsoft.EntityFrameworkCore;
using EmployeeModel = Employee.Api.Models.Employee;

namespace Employee.Api.Data;

public sealed class EmployeeDbContext(DbContextOptions<EmployeeDbContext> options) : DbContext(options)
{
    public DbSet<EmployeeModel> Employees => Set<EmployeeModel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var employee = modelBuilder.Entity<EmployeeModel>();
        employee.ToTable("employees");
        employee.HasKey(e => e.Id);
        employee.Property(e => e.Id).HasColumnName("id").ValueGeneratedOnAdd();
        employee.Property(e => e.FirstName).HasColumnName("first_name").HasMaxLength(100).IsRequired();
        employee.Property(e => e.LastName).HasColumnName("last_name").HasMaxLength(100).IsRequired();
        employee.Property(e => e.Email).HasColumnName("email").HasMaxLength(320).IsRequired();
        employee.Property(e => e.Department).HasColumnName("department").HasMaxLength(100);
        employee.Property(e => e.HireDate).HasColumnName("hire_date").IsRequired();
        employee.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        employee.HasIndex(e => e.Email).IsUnique();
    }
}
