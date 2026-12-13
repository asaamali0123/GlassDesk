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

        // 1. Ensure indexes exist first
        await _context.EnsureIndexesAsync();

        // 2. Seed Departments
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

        // 3. Seed Categories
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

        var allCategories = await _context.Categories.Find(_ => true).ToListAsync();

        // 4. Seed Default SLA Policy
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
            }
            catch (MongoWriteException) { }
        }

        // 5. Seed Demo Accounts (Development only)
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
            _logger.LogInformation("Seeded demo accounts.");
            }
        }

        // 6. Development-only Complaint Seeding if 0 complaints exist
        if (_environment.IsDevelopment())
        {
            var complaintCount = await _context.Complaints.CountDocumentsAsync(_ => true);
            if (complaintCount == 0 && allCategories.Count > 0)
            {
                await SeedDiverseComplaintsAsync(existingDepts, allCategories);
            }
            else if (await _context.ComplaintFeedbacks.CountDocumentsAsync(_ => true) == 0)
            {
                await BackfillDemoFeedbackAsync();
            }
        }

        _logger.LogInformation("--- Seeding check completed ---");
    }

    private async Task SeedDiverseComplaintsAsync(List<Department> departments, List<Category> categories)
    {
        _logger.LogInformation("Seeding 500 diverse, realistic operational complaints with full action history...");

        var rng = new Random(42);
        var now = DateTime.UtcNow;
        var usedPublicIds = new HashSet<string>();

        var localities = new[]
        {
            "Gulberg III", "Johar Town", "Model Town", "DHA Phase 5",
            "Lahore Cantt", "Iqbal Town", "Samanabad", "Shadman",
            "Wapda Town", "Township", "Faisal Town", "Garden Town"
        };

        var citizens = new[]
        {
            ("Ahmed Khan", "ahmed.k@example.com", "cit_001"),
            ("Fatima Ali", "fatima.a@example.com", "cit_002"),
            ("Usman Tariq", "usman.t@example.com", "cit_003"),
            ("Zainab Bibi", "zainab.b@example.com", "cit_004"),
            ("Hamza Malik", "hamza.m@example.com", "cit_005"),
            ("Ayesha Raza", "ayesha.r@example.com", "cit_006")
        };

        var complaints = new List<Complaint>();
        var actions = new List<ComplaintAction>();
        var feedbacks = new List<ComplaintFeedback>();

        for (int i = 1; i <= 500; i++)
        {
            var cat = categories[rng.Next(categories.Count)];
            var dept = departments.FirstOrDefault(d => d.Id == cat.DefaultDepartmentId) ?? departments[rng.Next(departments.Count)];
            var citizen = citizens[rng.Next(citizens.Length)];
            var locality = localities[rng.Next(localities.Length)];

            var daysAgo = rng.NextDouble() * 150.0;
            var createdAt = now.AddDays(-daysAgo);

            var priority = (PriorityLevel)(rng.Next(1, 5));
            var urgency = (UrgencyLevel)(Math.Min(3, (int)priority));

            int ackTargetHours = priority switch
            {
                PriorityLevel.Critical => 2,
                PriorityLevel.High => 4,
                PriorityLevel.Normal => 8,
                _ => 24
            };

            int resTargetHours = priority switch
            {
                PriorityLevel.Critical => 24,
                PriorityLevel.High => 48,
                PriorityLevel.Normal => 120,
                _ => 240
            };

            ComplaintStatus status;
            if (i <= 35) status = ComplaintStatus.Submitted;
            else if (i <= 85) status = ComplaintStatus.VerifiedAssigned;
            else if (i <= 215) status = ComplaintStatus.InProgress;
            else if (i <= 240) status = ComplaintStatus.Transferred;
            else if (i <= 280) status = ComplaintStatus.AwaitingCitizenReview;
            else if (i <= 435) status = ComplaintStatus.ResolvedCitizenConfirmed;
            else if (i <= 470) status = ComplaintStatus.ClosedNoCitizenResponse;
            else if (i <= 488) status = ComplaintStatus.Disputed;
            else status = ComplaintStatus.Reopened;

            var complaintId = ObjectId.GenerateNewId().ToString();

            string publicId;
            do
            {
                publicId = $"GD-{createdAt:yyyyMMdd}-{rng.Next(1000, 9999)}";
            } while (!usedPublicIds.Add(publicId));

            var c = new Complaint
            {
                Id = complaintId,
                PublicComplaintId = publicId,
                CitizenId = citizen.Item3,
                CitizenFullName = citizen.Item1,
                CitizenEmail = citizen.Item2,
                Title = $"{cat.Name} issue reported in {locality}",
                Description = $"Citizen observed persistent {cat.Name.ToLowerInvariant()} requiring municipal maintenance.",
                ApproximateArea = locality,
                CategoryId = cat.Id,
                CategoryName = cat.Name,
                CitizenUrgency = urgency,
                Status = status,
                CreatedAtUtc = createdAt,
                UpdatedAtUtc = createdAt
            };

            actions.Add(new ComplaintAction
            {
                Id = ObjectId.GenerateNewId().ToString(),
                ComplaintId = complaintId,
                PublicComplaintId = publicId,
                ActionType = "Submission",
                ActorId = citizen.Item3,
                ActorName = citizen.Item1,
                ActorRole = UserRole.Citizen,
                ToStatus = ComplaintStatus.Submitted,
                Reason = "Citizen complaint submitted.",
                PublicSummary = $"Complaint filed under category '{cat.Name}'.",
                TimestampUtc = createdAt
            });

            if (status != ComplaintStatus.Submitted)
            {
                var verifiedAt = createdAt.AddMinutes(rng.Next(30, 240));
                c.OfficialPriority = priority;
                c.PriorityReason = $"Verified as {priority} priority due to reported severity and locality risk.";
                c.AssignedDepartmentId = dept.Id;
                c.AssignedDepartmentName = dept.Name;
                c.AssignedAtUtc = verifiedAt;
                c.UpdatedAtUtc = verifiedAt;

                c.AckSlaStartedAtUtc = verifiedAt;
                c.AckDeadlineUtc = verifiedAt.AddHours(ackTargetHours);
                c.ResolutionSlaStartedAtUtc = verifiedAt;
                c.ResolutionSlaDeadlineUtc = verifiedAt.AddHours(resTargetHours);
                c.SlaPolicyVersion = 1;

                actions.Add(new ComplaintAction
                {
                    Id = ObjectId.GenerateNewId().ToString(),
                    ComplaintId = complaintId,
                    PublicComplaintId = publicId,
                    ActionType = "Verification & Routing",
                    ActorId = "usr_verifier_01",
                    ActorName = "Chief Verification Officer",
                    ActorRole = UserRole.VerificationOfficer,
                    FromStatus = ComplaintStatus.Submitted,
                    ToStatus = ComplaintStatus.VerifiedAssigned,
                    Reason = c.PriorityReason,
                    PublicSummary = $"Verified and routed to {dept.Name}.",
                    TimestampUtc = verifiedAt
                });

                if (status != ComplaintStatus.VerifiedAssigned)
                {
                    bool ackOnTime = rng.NextDouble() < 0.85;
                    var ackElapsed = ackOnTime ? rng.Next(15, ackTargetHours * 50) : rng.Next(ackTargetHours * 65, ackTargetHours * 120);
                    var ackAt = verifiedAt.AddMinutes(ackElapsed);
                    c.AcknowledgedAtUtc = ackAt;
                    c.AckSlaMet = ackOnTime;
                    c.UpdatedAtUtc = ackAt;

                    actions.Add(new ComplaintAction
                    {
                        Id = ObjectId.GenerateNewId().ToString(),
                        ComplaintId = complaintId,
                        PublicComplaintId = publicId,
                        ActionType = "Department Acknowledgment",
                        ActorId = $"usr_dept_{dept.Code.ToLowerInvariant()}",
                        ActorName = $"{dept.Name} Officer",
                        ActorRole = UserRole.DepartmentOfficer,
                        FromStatus = ComplaintStatus.VerifiedAssigned,
                        ToStatus = ComplaintStatus.InProgress,
                        Reason = "Investigation initiated by field crew.",
                        PublicSummary = $"Complaint acknowledged by {dept.Name}.",
                        TimestampUtc = ackAt
                    });

                    var progressAt = ackAt.AddHours(rng.Next(2, 24));
                    actions.Add(new ComplaintAction
                    {
                        Id = ObjectId.GenerateNewId().ToString(),
                        ComplaintId = complaintId,
                        PublicComplaintId = publicId,
                        ActionType = "Progress Update",
                        ActorId = $"usr_dept_{dept.Code.ToLowerInvariant()}",
                        ActorName = $"{dept.Name} Officer",
                        ActorRole = UserRole.DepartmentOfficer,
                        FromStatus = ComplaintStatus.InProgress,
                        ToStatus = ComplaintStatus.InProgress,
                        Reason = "Work crew deployed to site for assessment and repair.",
                        PublicSummary = "Repair work in progress.",
                        TimestampUtc = progressAt
                    });
                    c.UpdatedAtUtc = progressAt;

                    if (status == ComplaintStatus.Transferred)
                    {
                        var otherDepts = departments.Where(d => d.Id != dept.Id).ToList();
                        var targetDept = otherDepts[rng.Next(otherDepts.Count)];
                        var transferAt = progressAt.AddHours(rng.Next(1, 12));
                        c.PreviousDepartmentId = dept.Id;
                        c.PreviousDepartmentName = dept.Name;
                        c.AssignedDepartmentId = targetDept.Id;
                        c.AssignedDepartmentName = targetDept.Name;
                        c.TransferCount = 1;
                        c.TransferredAtUtc = transferAt;
                        c.UpdatedAtUtc = transferAt;

                        actions.Add(new ComplaintAction
                        {
                            Id = ObjectId.GenerateNewId().ToString(),
                            ComplaintId = complaintId,
                            PublicComplaintId = publicId,
                            ActionType = "Department Transfer",
                            ActorId = $"usr_dept_{dept.Code.ToLowerInvariant()}",
                            ActorName = $"{dept.Name} Officer",
                            ActorRole = UserRole.DepartmentOfficer,
                            FromStatus = ComplaintStatus.InProgress,
                            ToStatus = ComplaintStatus.Transferred,
                            Reason = $"Jurisdictional transfer from {dept.Name} to {targetDept.Name}.",
                            PublicSummary = $"Transferred to {targetDept.Name}.",
                            TimestampUtc = transferAt
                        });
                    }

                    if (status == ComplaintStatus.AwaitingCitizenReview ||
                        status == ComplaintStatus.ResolvedCitizenConfirmed ||
                        status == ComplaintStatus.ClosedNoCitizenResponse ||
                        status == ComplaintStatus.Disputed ||
                        status == ComplaintStatus.Reopened)
                    {
                        bool resOnTime = rng.NextDouble() < 0.80;
                        var resMinutes = resOnTime ? rng.Next(60, resTargetHours * 50) : rng.Next(resTargetHours * 65, resTargetHours * 110);
                        var resAt = verifiedAt.AddMinutes(resMinutes);

                        c.ResolutionSummary = "Operational repair completed and verified by supervisor.";
                        c.ResolvedByUserId = $"usr_dept_{dept.Code.ToLowerInvariant()}";
                        c.ResolvedByName = $"{dept.Name} Officer";
                        c.ResolutionSubmittedAtUtc = resAt;
                        c.ResolutionSlaStoppedAtUtc = resAt;
                        c.ResolutionSlaMet = resOnTime;
                        c.ReviewDeadlineUtc = resAt.AddDays(7);
                        c.UpdatedAtUtc = resAt;

                        actions.Add(new ComplaintAction
                        {
                            Id = ObjectId.GenerateNewId().ToString(),
                            ComplaintId = complaintId,
                            PublicComplaintId = publicId,
                            ActionType = "Proposed Resolution",
                            ActorId = $"usr_dept_{dept.Code.ToLowerInvariant()}",
                            ActorName = $"{dept.Name} Officer",
                            ActorRole = UserRole.DepartmentOfficer,
                            FromStatus = ComplaintStatus.InProgress,
                            ToStatus = ComplaintStatus.AwaitingCitizenReview,
                            Reason = c.ResolutionSummary,
                            PublicSummary = "Resolution proposed. 7-day citizen review window opened.",
                            TimestampUtc = resAt
                        });

                        if (status == ComplaintStatus.ResolvedCitizenConfirmed)
                        {
                            var confirmedAt = resAt.AddDays(rng.Next(1, 6));
                            c.ClosedAtUtc = confirmedAt;
                            c.ClosureReason = "Citizen confirmed resolution.";
                            c.UpdatedAtUtc = confirmedAt;

                            if (rng.NextDouble() < 0.78)
                            {
                                c.HasCitizenFeedback = true;
                                feedbacks.Add(CreateSeededFeedback(c, confirmedAt, rng));
                            }

                            actions.Add(new ComplaintAction
                            {
                                Id = ObjectId.GenerateNewId().ToString(),
                                ComplaintId = complaintId,
                                PublicComplaintId = publicId,
                                ActionType = "Citizen Confirmation",
                                ActorId = citizen.Item3,
                                ActorName = citizen.Item1,
                                ActorRole = UserRole.Citizen,
                                FromStatus = ComplaintStatus.AwaitingCitizenReview,
                                ToStatus = ComplaintStatus.ResolvedCitizenConfirmed,
                                Reason = "Citizen confirmed the issue is resolved satisfactorily.",
                                PublicSummary = "Case successfully closed upon citizen confirmation.",
                                TimestampUtc = confirmedAt
                            });
                        }
                        else if (status == ComplaintStatus.ClosedNoCitizenResponse)
                        {
                            var closedAt = resAt.AddDays(7);
                            c.ClosedAtUtc = closedAt;
                            c.ClosureReason = "7-day citizen review window elapsed without response.";
                            c.UpdatedAtUtc = closedAt;

                            actions.Add(new ComplaintAction
                            {
                                Id = ObjectId.GenerateNewId().ToString(),
                                ComplaintId = complaintId,
                                PublicComplaintId = publicId,
                                ActionType = "Auto Closure",
                                ActorId = "system_scheduler",
                                ActorName = "System",
                                ActorRole = UserRole.Administrator,
                                FromStatus = ComplaintStatus.AwaitingCitizenReview,
                                ToStatus = ComplaintStatus.ClosedNoCitizenResponse,
                                Reason = "7-day review expired.",
                                PublicSummary = "Closed automatically (no citizen response).",
                                TimestampUtc = closedAt
                            });
                        }
                        else if (status == ComplaintStatus.Disputed || status == ComplaintStatus.Reopened)
                        {
                            var disputeAt = resAt.AddDays(rng.Next(1, 5));
                            c.DisputeReason = "Citizen reported the repair was incomplete or problem reoccurred.";
                            c.DisputedAtUtc = disputeAt;
                            c.UpdatedAtUtc = disputeAt;

                            actions.Add(new ComplaintAction
                            {
                                Id = ObjectId.GenerateNewId().ToString(),
                                ComplaintId = complaintId,
                                PublicComplaintId = publicId,
                                ActionType = "Citizen Dispute",
                                ActorId = citizen.Item3,
                                ActorName = citizen.Item1,
                                ActorRole = UserRole.Citizen,
                                FromStatus = ComplaintStatus.AwaitingCitizenReview,
                                ToStatus = ComplaintStatus.Disputed,
                                Reason = c.DisputeReason,
                                PublicSummary = "Citizen disputed proposed resolution.",
                                TimestampUtc = disputeAt
                            });

                            if (status == ComplaintStatus.Reopened)
                            {
                                var reopenAt = disputeAt.AddHours(rng.Next(6, 24));
                                c.ReopenCount = 1;
                                c.ReopenReason = "Supervisor upheld dispute; assigned back for field re-work.";
                                c.ReopenedAtUtc = reopenAt;
                                c.SupervisorDecisionReason = "Re-work approved.";
                                c.SupervisorDecisionAtUtc = reopenAt;
                                c.SupervisorActorName = "Civic Operations Supervisor";
                                c.UpdatedAtUtc = reopenAt;

                                actions.Add(new ComplaintAction
                                {
                                    Id = ObjectId.GenerateNewId().ToString(),
                                    ComplaintId = complaintId,
                                    PublicComplaintId = publicId,
                                    ActionType = "Reopening Decision",
                                    ActorId = "usr_supervisor_01",
                                    ActorName = "Civic Operations Supervisor",
                                    ActorRole = UserRole.Supervisor,
                                    FromStatus = ComplaintStatus.Disputed,
                                    ToStatus = ComplaintStatus.Reopened,
                                    Reason = c.ReopenReason,
                                    PublicSummary = "Complaint reopened for rework by supervisor.",
                                    TimestampUtc = reopenAt
                                });
                            }
                        }
                    }
                }
            }

            complaints.Add(c);
        }

        await _context.Complaints.InsertManyAsync(complaints);
        await _context.ComplaintActions.InsertManyAsync(actions);
        if (feedbacks.Count > 0)
        {
            await _context.ComplaintFeedbacks.InsertManyAsync(feedbacks);
        }

        _logger.LogInformation("Successfully seeded 500 diverse complaints, {ActionCount} actions, and {FeedbackCount} citizen feedback records.", actions.Count, feedbacks.Count);
    }

    private async Task BackfillDemoFeedbackAsync()
    {
        var eligible = await _context.Complaints
            .Find(c => c.Status == ComplaintStatus.ResolvedCitizenConfirmed && c.HasCitizenFeedback)
            .ToListAsync();

        if (eligible.Count == 0) return;

        var rng = new Random(2026);
        var feedbacks = eligible
            .Select(c => CreateSeededFeedback(c, c.ClosedAtUtc ?? c.UpdatedAtUtc ?? DateTime.UtcNow, rng))
            .ToList();

        await _context.ComplaintFeedbacks.InsertManyAsync(feedbacks);
        _logger.LogInformation("Backfilled {FeedbackCount} citizen feedback records for existing demo complaints.", feedbacks.Count);
    }

    private static ComplaintFeedback CreateSeededFeedback(Complaint c, DateTime submittedAtUtc, Random rng)
    {
        int roll = rng.Next(100);
        int rating = roll < 35 ? 5 : (roll < 70 ? 4 : (roll < 88 ? 3 : (roll < 96 ? 2 : 1)));
        string? comment = rating >= 4
            ? "Issue resolved satisfactorily by the assigned department team."
            : (rating == 3 ? "Resolved, though response time could be faster." : "Resolution took longer than expected.");

        return new ComplaintFeedback
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ComplaintId = c.Id,
            PublicComplaintId = c.PublicComplaintId,
            CitizenId = c.CitizenId,
            AssignedDepartmentId = c.AssignedDepartmentId,
            AssignedDepartmentName = c.AssignedDepartmentName,
            OutcomeStatusAtFeedback = c.Status,
            Rating = rating,
            Comment = comment,
            SubmittedAtUtc = submittedAtUtc
        };
    }
}