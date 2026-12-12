using CloudinaryDotNet;
using Control_de_viajes.Data;
using Control_de_viajes.Models;
using Control_de_viajes.Security;
using Control_de_viajes.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

var jwtConfiguration = JwtConfiguration.From(builder.Configuration);
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:DefaultConnection must be provided through the deployment environment.");
}

var cloudinaryCloudName = builder.Configuration["Cloudinary:CloudName"];
var cloudinaryApiKey = builder.Configuration["Cloudinary:ApiKey"];
var cloudinaryApiSecret = builder.Configuration["Cloudinary:ApiSecret"];
if (string.IsNullOrWhiteSpace(cloudinaryCloudName)
    || string.IsNullOrWhiteSpace(cloudinaryApiKey)
    || string.IsNullOrWhiteSpace(cloudinaryApiSecret))
{
    throw new InvalidOperationException(
        "Cloudinary:CloudName, Cloudinary:ApiKey, and Cloudinary:ApiSecret must be provided through the deployment environment.");
}

var configuredOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (configuredOrigins.Length == 0 && builder.Environment.IsProduction())
{
    throw new InvalidOperationException(
        "Cors:AllowedOrigins must contain the exact HTTPS frontend origins in production.");
}

var allowedOrigins = configuredOrigins.Length > 0
    ? configuredOrigins.Select(origin => origin.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
    : ["http://localhost:5173", "http://127.0.0.1:5173"];

foreach (var origin in allowedOrigins)
{
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsedOrigin)
        || parsedOrigin.AbsolutePath != "/"
        || !string.IsNullOrEmpty(parsedOrigin.Query)
        || !string.IsNullOrEmpty(parsedOrigin.Fragment)
        || origin.Contains('*', StringComparison.Ordinal)
        || (builder.Environment.IsProduction() && parsedOrigin.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException(
            "Cors:AllowedOrigins contains an invalid origin. Use exact origins without paths, wildcards, queries, or fragments; production origins must use HTTPS.");
    }
}


// 1. CONFIGURACIÓN DE LÍMITES (100MB para Videos)
builder.Services.Configure<KestrelServerOptions>(options =>
{
    options.Limits.MaxRequestBodySize = 100 * 1024 * 1024; // 100MB
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 100 * 1024 * 1024; // 100MB
});

//  CLOUDINARY
builder.Services.AddSingleton(new Cloudinary(new Account(
  cloudinaryCloudName,
  cloudinaryApiKey,
  cloudinaryApiSecret
)));

//  LIMITES
builder.Services.Configure<KestrelServerOptions>(options =>
{
    options.Limits.MaxRequestBodySize = 100 * 1024 * 1024;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 100 * 1024 * 1024;
});

// DB
builder.Services.AddDbContext<AppDbContext>(options =>
  options.UseNpgsql(connectionString));

builder.Services
    .AddOptions<PhotoRequirementsOptions>()
    .Bind(builder.Configuration.GetSection(PhotoRequirementsOptions.SectionName))
    .Validate(
        options => options.HasSupportedVersion,
        "PhotoRequirements:ActiveVersion must be 1 or 2.")
    .ValidateOnStart();

// CORS uses explicit origins; it is not an authentication control.
builder.Services.AddCors(options =>
{
    options.AddPolicy("PermitirReact", policy =>
    {
        policy.WithOrigins(allowedOrigins)
           .AllowAnyHeader()
           .AllowAnyMethod();
    });
});

builder.Services.AddSingleton(jwtConfiguration);
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddSingleton<LoginAttemptLimiter>();
builder.Services.AddScoped<TripAccessService>();
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.RequireHttpsMetadata = true;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtConfiguration.SigningKey)),
            ValidateIssuer = true,
            ValidIssuer = jwtConfiguration.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtConfiguration.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role"
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddControllers();
builder.Services.AddScoped<TripMutationCoordinator>();
builder.Services.AddSingleton<ITripPhotoStorage, CloudinaryTripPhotoStorage>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseCors("PermitirReact");
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();

public partial class Program { }
