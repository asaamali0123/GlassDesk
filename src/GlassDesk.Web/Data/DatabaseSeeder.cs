using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using Microsoft.Extensions.Hosting;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Data;

public class DatabaseSeeder
{
    private readonly GlassDeskDbContext _context;
    private readonly IPasswordService _passwordService;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<DatabaseSeeder> _logger;

    public DatabaseSeeder(
        GlassDeskDbContext context,
        IPasswordService passwordService,
        IWebHostEnvironment environment,
        ILogger<DatabaseSeeder> logger)
    {
        _context = context;
        _passwordService = passwordService;
        _environment = environment;
        _logger = logger;
    }

    public async Task SeedAsync()
    {
        _logger.LogInformation("--- Starting Glass Desk database verification and seed ---");

        await _context.EnsureIndexesAsync();

        // 1. Seed Departments (all environments)
        var existingDepts = await _context.Departments.Find(_ => true).ToListAsync();
        if (existingDepts.Count == 0)
        {
            var deptsToInsert = new List<Department>
            {
                new() { Id = ObjectId.GenerateNewId().ToString(), Name = "Municipal Services", Code = "MS", IsActive = true, CreatedAtUtc = DateTime.UtcNow },
                new() { Id = ObjectId.GenerateNewId().ToString(), Name = "Water and Sanitation", Code = "WS", IsActive = true, CreatedAtUtc = DateTime.UtcNow },
                new() { Id = ObjectId.GenerateNewId().ToString(), Name = "Public Health-Service Administration", Code = "PH", IsActive = true, CreatedAtUtc = DateTime.UtcNow },
                new() { Id = ObjectId.GenerateNewId().ToString(), Name = "Public Education-Service Administration", Code = "PE", IsActive = true, CreatedAtUtc = DateTime.UtcNow },
                new() { Id = ObjectId.GenerateNewId().ToString(), Name = "Transport and Road Services", Code = "TR", IsActive = true, CreatedAtUtc = DateTime.UtcNow }
            };

            await _context.Departments.InsertManyAsync(deptsToInsert);
            existingDepts = deptsToInsert;
            _logger.LogInformation("Seeded 5 core departments successfully.");
        }

        var deptDict = existingDepts.ToDictionary(d => d.Code, d => d);

        // 2. Seed Categories (all environments)
        var categoryCount = await _context.Categories.CountDocumentsAsync(_ => true);
        if (categoryCount == 0)
        {
            var categories = new List<Category>();

            void AddCat(string name, string code)
            {
                if (deptDict.TryGetValue(code, out var d))
                {
                    categories.Add(new Category
                    {
                        Id = ObjectId.GenerateNewId().ToString(),
                        Name = name,
                        DefaultDepartmentId = d.Id,
                        DefaultDepartmentName = d.Name,
                        IsActive = true
                    });
                }
            }

            AddCat("Street Cleaning & Debris", "MS");
            AddCat("Illegal Waste Dumping", "MS");
            AddCat("Public Park Maintenance", "MS");

            AddCat("Broken Water Pipe / Leak", "WS");
            AddCat("Sewage Overflow", "WS");
            AddCat("Contaminated Water Supply", "WS");

            AddCat("Clinic Hygiene Concern", "PH");
            AddCat("Pest / Disease Vector Outbreak", "PH");
            AddCat("Improper Medical Waste", "PH");

            AddCat("School Facility Damage", "PE");
            AddCat("Unsafe School Surroundings", "PE");

            AddCat("Pothole / Road Surface Damage", "TR");
            AddCat("Traffic Signal Malfunction", "TR");
            AddCat("Missing or Damaged Signage", "TR");

            await _context.Categories.InsertManyAsync(categories);
            _logger.LogInformation("Seeded 14 predefined complaint categories.");
        }

        // 3. Seed Default SLA Policy (all environments)
        var existingSla = await _context.SlaSettings.Find(s => s.PolicyKey == "default").FirstOrDefaultAsync();
        if (existingSla == null)
        {
            var defaultSla = new SlaSettings
            {
                Id = ObjectId.GenerateNewId().ToString(),
                PolicyKey = "default",
                Version = 1,
                CriticalAckHours = 2,
                CriticalResolutionHours = 24,
                HighAckHours = 4,
                HighResolutionHours = 48,
                NormalAckHours = 8,
                NormalResolutionHours = 120,
                LowAckHours = 24,
                LowResolutionHours = 240,
                UpdatedAtUtc = DateTime.UtcNow,
                UpdatedByName = "System Baseline Seed"
            };

            try
            {
                await _context.SlaSettings.InsertOneAsync(defaultSla);
                _logger.LogInformation("Seeded default SLA settings (2h/24h, 4h/48h, 8h/5d, 24h/10d).");
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // Safe under concurrent startup
            }
        }

        // 4. Seed Academic Demo Accounts ONLY in Development
        if (_environment.IsDevelopment())
        {
            var userCount = await _context.Users.CountDocumentsAsync(_ => true);
            if (userCount == 0)
            {
                const string defaultPassword = "GlassDesk2026!Pass";

                User CreateUser(string email, string fullName, UserRole role, string? deptCode = null)
                {
                    var user = new User
                    {
                        Id = ObjectId.GenerateNewId().ToString(),
                        Email = email,
                        NormalizedEmail = email.ToUpperInvariant(),
                        FullName = fullName,
                        Role = role,
                        IsActive = true,
                        CreatedAtUtc = DateTime.UtcNow
                    };

                    if (deptCode != null && deptDict.TryGetValue(deptCode, out var d))
                    {
                        user.DepartmentId = d.Id;
                        user.DepartmentName = d.Name;
                    }

                    user.PasswordHash = _passwordService.HashPassword(user, defaultPassword);
                    return user;
                }

                var demoUsers = new List<User>
                {
                    CreateUser("admin@glassdesk.local", "System Administrator", UserRole.Administrator),
                    CreateUser("verifier@glassdesk.local", "Chief Verification Officer", UserRole.VerificationOfficer),
                    CreateUser("supervisor@glassdesk.local", "Civic Operations Supervisor", UserRole.Supervisor),
                    CreateUser("dept.water@glassdesk.local", "Water & Sanitation Lead", UserRole.DepartmentOfficer, "WS"),
                    CreateUser("dept.roads@glassdesk.local", "Roads & Transit Officer", UserRole.DepartmentOfficer, "TR"),
                    CreateUser("citizen@glassdesk.local", "Demo Citizen Ahmed", UserRole.Citizen)
                };

                await _context.Users.InsertManyAsync(demoUsers);
                _logger.LogInformation("Seeded 6 Development demo accounts.");
            }
        }
        else
        {
            _logger.LogInformation("Non-Development environment detected; skipping demo credential account seeding.");
        }

        _logger.LogInformation("--- Seeding check completed ---");
    }
}