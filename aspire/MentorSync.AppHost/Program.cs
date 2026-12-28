using System.Globalization;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// Azure blob storage
var azureStorage = builder.AddAzureStorage("mentor-sync-storage");

if (!builder.ExecutionContext.IsPublishMode)
{
	azureStorage.RunAsEmulator(azurite =>
		azurite.WithLifetime(ContainerLifetime.Persistent)
			   .WithDataVolume(name: "emulator-local-storage"));
}

var blobs = azureStorage.AddBlobs("files-blobs");

// Azure postgres database
var usernamePostgres = builder.AddParameter("postgre-username", secret: true);
var passwordPostgres = builder.AddParameter("postgre-password", secret: true);

var postgres = builder.AddAzurePostgresFlexibleServer("postgres-db")
					  .WithPasswordAuthentication(usernamePostgres, passwordPostgres);

if (!builder.ExecutionContext.IsPublishMode)
{
	postgres = postgres.RunAsContainer(b =>
	{
		b.WithImageTag("17.6");
		b.WithPgAdmin(cb =>
			cb.WithImageTag("latest").WithLifetime(ContainerLifetime.Persistent));
		b.WithDataVolume(name: "postgres-data", isReadOnly: false);
		b.WithLifetime(ContainerLifetime.Persistent);
	});
}

var postgresDb = postgres.AddDatabase("MentorSyncDb");

// mongo database
var userNameMongo = builder.AddParameter("mongo-username", secret: true);
var mongoPassword = builder.AddParameter("mongo-password", secret: true);

var mongo = builder.AddMongoDB("mongo", userName: userNameMongo, password: mongoPassword)
				   .WithDataVolume("mongo-data")
				   .WithLifetime(ContainerLifetime.Persistent)
				   .WithMongoExpress(cb =>
						cb.WithImageTag("latest").WithLifetime(ContainerLifetime.Persistent));
var mongodb = mongo.AddDatabase("mongodb");

// Azure SMTP server
var csKeyVault = builder.AddParameter("cs-keyvault", secret: true);

builder.AddBicepTemplate(name: "communication-service", "../bicep-templates/communication-service.module.bicep")
								  .WithParameter(name: "isProd", value: false)
								  .WithParameter("communicationServiceName", "cs-mentorsync-dev")
								  .WithParameter("emailServiceName", "es-mentorsync-dev")
								  .WithParameter("keyVaultName", csKeyVault);

var smtpConnectionString = builder.Configuration.GetValue<string>("cs-connectionString");

// migrations service
builder.AddDotnetProject("migration-service", "../../src/MentorSync.MigrationService/MentorSync.MigrationService.csproj")
	.WithReference(postgresDb)
	.WaitFor(postgresDb);

var uiPort = builder.Configuration.GetValue<int>("UI_PORT");

// API project
var api = builder.AddDotnetProject("api", "../../src/MentorSync.API/MentorSync.API.csproj")
	.WithExternalHttpEndpoints()
	.WithReference(blobs)
	.WaitFor(blobs)
	.WithReference(postgresDb)
	.WaitFor(postgresDb)
	.WithReference(mongodb)
	.WaitFor(mongodb)
	.WithEnvironment("ConnectionStrings__EmailService", smtpConnectionString)
	.WithEnvironment(name: "UI_PORT", value: uiPort.ToString(CultureInfo.InvariantCulture));

const string uiDirectory = "../../src/MentorSync.UI";

if (builder.ExecutionContext.IsPublishMode)
{
	builder.AddDockerfile("ui", uiDirectory)
		.WithReference(api)
		.WithHttpEndpoint(targetPort: 8000)
		.WithExternalHttpEndpoints();
}
else
{
	builder.AddViteApp(name: "ui", appDirectory: uiDirectory)
		.WithReference(api)
		.WaitFor(api)
		.WithEnvironment("BROWSER", "none")
		.WithEndpoint("http", endpoint => endpoint.Port = uiPort)
		.WithExternalHttpEndpoints();
}

await builder.Build().RunAsync().ConfigureAwait(false);
