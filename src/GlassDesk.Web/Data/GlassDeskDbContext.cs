using GlassDesk.Web.Domain.Entities;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace GlassDesk.Web.Data;

public class GlassDeskDbContext
{
    private readonly IMongoDatabase _database;

    public GlassDeskDbContext(IOptions<MongoDbSettings> settings)
    {
        var client = new MongoClient(settings.Value.ConnectionString);
        _database = client.GetDatabase(settings.Value.DatabaseName);
    }

    // Typed collections matching our domain
    public IMongoCollection<User> Users =>
        _database.GetCollection<User>("users");

    public IMongoCollection<Department> Departments =>
        _database.GetCollection<Department>("departments");

    public IMongoCollection<Category> Categories =>
        _database.GetCollection<Category>("categories");

    public IMongoCollection<Complaint> Complaints =>
        _database.GetCollection<Complaint>("complaints");

    public IMongoCollection<ComplaintAction> ComplaintActions =>
        _database.GetCollection<ComplaintAction>("complaintActions");

    /// <summary>
    /// Creates essential MongoDB indexes if they do not already exist.
    /// </summary>
    public async Task EnsureIndexesAsync()
    {
        // 1. Unique index on PublicComplaintId
        var complaintIndexBuilder = Builders<Complaint>.IndexKeys;
        var publicIdIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.PublicComplaintId),
            new CreateIndexOptions { Unique = true, Name = "ux_complaints_public_id" }
        );
        var citizenIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.CitizenId).Descending(c => c.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_complaints_citizen_created" }
        );
        var statusDeptIndexModel = new CreateIndexModel<Complaint>(
            complaintIndexBuilder.Ascending(c => c.Status).Ascending(c => c.AssignedDepartmentId),
            new CreateIndexOptions { Name = "ix_complaints_status_dept" }
        );

        await Complaints.Indexes.CreateManyAsync(new[]
        {
            publicIdIndexModel,
            citizenIndexModel,
            statusDeptIndexModel
        });

        // 2. Unique index on NormalizedEmail for Users
        var userIndexBuilder = Builders<User>.IndexKeys;
        var emailIndexModel = new CreateIndexModel<User>(
            userIndexBuilder.Ascending(u => u.NormalizedEmail),
            new CreateIndexOptions { Unique = true, Name = "ux_users_normalized_email" }
        );

        await Users.Indexes.CreateOneAsync(emailIndexModel);

        // 3. Index on ComplaintActions for chronological timeline queries
        var actionIndexBuilder = Builders<ComplaintAction>.IndexKeys;
        var actionTimelineModel = new CreateIndexModel<ComplaintAction>(
            actionIndexBuilder.Ascending(a => a.ComplaintId).Ascending(a => a.TimestampUtc),
            new CreateIndexOptions { Name = "ix_actions_complaint_timeline" }
        );

        await ComplaintActions.Indexes.CreateOneAsync(actionTimelineModel);
    }
}