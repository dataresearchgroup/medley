using Markdig;
using Medley.Application.Configuration;
using Medley.Application.Integrations.Models.Zendesk;
using Medley.Application.Interfaces;
using Medley.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Medley.Application.Integrations.Services;

/// <summary>
/// Service for Zendesk Help Center integration
/// </summary>
public class ZendeskService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ZendeskSettings _settings;
    private readonly ILogger<ZendeskService> _logger;
    private readonly IRepository<Article> _articleRepository;
    private readonly IUnitOfWork _unitOfWork;
    
    // Track visited articles to prevent infinite recursion
    private readonly HashSet<Guid> _visitedArticles = new();
    private const int MaxRecursionDepth = 20;
    
    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly MarkdownPipeline _markdownPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    public ZendeskService(
        IHttpClientFactory httpClientFactory,
        IOptions<ZendeskSettings> settings,
        IRepository<Article> articleRepository,
        IUnitOfWork unitOfWork,
        ILogger<ZendeskService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _settings = settings.Value;
        _articleRepository = articleRepository;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    /// <summary>
    /// Creates and configures an authenticated HttpClient for Zendesk API
    /// </summary>
    private HttpClient CreateAuthenticatedClient()
    {
        var httpClient = _httpClientFactory.CreateClient();
        httpClient.BaseAddress = new Uri($"https://{_settings.Subdomain}.zendesk.com/");
        
        // Basic authentication: {email}/token:{api_token} base64 encoded
        var credentials = $"{_settings.Email}/token:{_settings.ApiToken}";
        var encodedCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", encodedCredentials);
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        return httpClient;
    }

    /// <summary>
    /// Converts markdown content to HTML for Zendesk
    /// </summary>
    private static string? ConvertMarkdownToHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return markdown;
        }

        try
        {
            return Markdown.ToHtml(markdown, _markdownPipeline);
        }
        catch (Exception)
        {
            // If markdown conversion fails, return the original content
            return markdown;
        }
    }

    /// <summary>
    /// Strips the first H1 heading from markdown content if it matches the title
    /// </summary>
    private static string? StripH1IfMatchesTitle(string? markdown, string title)
    {
        if (string.IsNullOrWhiteSpace(markdown) || string.IsNullOrWhiteSpace(title))
        {
            return markdown;
        }

        try
        {
            // Pattern to match first H1: # Title at the start of content (possibly with leading whitespace)
            var h1Pattern = @"^\s*#\s+(.+?)(\r?\n|$)";
            var match = Regex.Match(markdown, h1Pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(1));

            if (match.Success)
            {
                var h1Text = match.Groups[1].Value.Trim();
                
                // If H1 matches the title, remove it
                if (h1Text.Equals(title, StringComparison.Ordinal))
                {
                    return Regex.Replace(markdown, h1Pattern, string.Empty, RegexOptions.Multiline, TimeSpan.FromSeconds(1)).TrimStart();
                }
            }

            return markdown;
        }
        catch (Exception)
        {
            // If regex fails, return the original content
            return markdown;
        }
    }

    /// <summary>
    /// Creates a new article in Zendesk Help Center
    /// </summary>
    /// <param name="title">Article title</param>
    /// <param name="body">Article body (markdown content)</param>
    /// <param name="sectionId">Section ID where the article should be created</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Zendesk article ID</returns>
    public async Task<string> CreateArticleAsync(
        string title,
        string? body,
        long sectionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = CreateAuthenticatedClient();
            var requestUri = $"api/v2/help_center/{_settings.Locale}/sections/{sectionId}/articles";

            _logger.LogInformation("Creating article in section {SectionId} - PermissionGroupId: {PermissionGroupId}, UserSegmentId: {UserSegmentId}, Locale: {Locale}",
                sectionId, _settings.PermissionGroupId, _settings.UserSegmentId, _settings.Locale);

            // Strip H1 if it matches the title (Zendesk displays title separately)
            var contentWithoutRedundantH1 = StripH1IfMatchesTitle(body, title);
            
            // Convert markdown to HTML for Zendesk
            var htmlBody = ConvertMarkdownToHtml(contentWithoutRedundantH1);

            var request = new ZendeskArticleRequest
            {
                Article = new ZendeskArticleData
                {
                    Title = title,
                    Body = htmlBody,
                    Locale = _settings.Locale,
                    UserSegmentId = _settings.UserSegmentId,
                    PermissionGroupId = _settings.PermissionGroupId
                },
                NotifySubscribers = false // Don't spam subscribers during sync
            };

            var jsonContent = JsonSerializer.Serialize(request);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            _logger.LogInformation("Creating Zendesk article: {Title} at {BaseUrl}{RequestUri}", 
                title, httpClient.BaseAddress, requestUri);
            _logger.LogInformation("Request body: {Body}", jsonContent);

            var response = await httpClient.PostAsync(requestUri, content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Failed to create Zendesk article. Status: {StatusCode}, Response: {Response}",
                    response.StatusCode, errorContent);
                
                throw new HttpRequestException($"Zendesk API returned {response.StatusCode}: {errorContent}");
            }

            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            var articleResponse = JsonSerializer.Deserialize<ZendeskArticleResponse>(responseContent, _jsonOptions);

            if (articleResponse?.Article == null)
            {
                throw new InvalidOperationException("Failed to deserialize Zendesk article response");
            }

            var articleId = articleResponse.Article.Id.ToString();
            _logger.LogInformation("Successfully created Zendesk article {ArticleId}: {Title}", articleId, title);

            return articleId;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating Zendesk article: {Title}", title);
            throw;
        }
    }

    /// <summary>
    /// Updates an existing article in Zendesk Help Center
    /// </summary>
    /// <param name="zendeskArticleId">Zendesk article ID</param>
    /// <param name="title">Updated article title</param>
    /// <param name="body">Updated article body (markdown content)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    public async Task UpdateArticleAsync(
        string zendeskArticleId,
        string title,
        string? body,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = CreateAuthenticatedClient();
            // Use translations endpoint to update article content (title, body, draft status)
            var requestUri = $"api/v2/help_center/articles/{zendeskArticleId}/translations/{_settings.Locale}";

            // Strip H1 if it matches the title (Zendesk displays title separately)
            var contentWithoutRedundantH1 = StripH1IfMatchesTitle(body, title);
            
            // Convert markdown to HTML for Zendesk
            var htmlBody = ConvertMarkdownToHtml(contentWithoutRedundantH1);

            var request = new ZendeskTranslationUpdateRequest
            {
                Translation = new ZendeskTranslationUpdateData
                {
                    Title = title,
                    Body = htmlBody,
                    Draft = false // Ensure article is published, not in draft
                }
            };

            var jsonContent = JsonSerializer.Serialize(request);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            _logger.LogInformation("Updating Zendesk article {ArticleId}: {Title} at {BaseUrl}{RequestUri}", 
                zendeskArticleId, title, httpClient.BaseAddress, requestUri);
            _logger.LogInformation("Request body: {Body}", jsonContent);

            var response = await httpClient.PutAsync(requestUri, content, cancellationToken);

            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Failed to update Zendesk article {ArticleId}. Status: {StatusCode}, Response: {Response}",
                    zendeskArticleId, response.StatusCode, responseContent);
                
                throw new HttpRequestException($"Zendesk API returned {response.StatusCode}: {responseContent}");
            }

            _logger.LogInformation("Successfully updated Zendesk article {ArticleId}: {Title}", zendeskArticleId, title);
            _logger.LogDebug("Response body: {Response}", responseContent);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating Zendesk article {ArticleId}: {Title}", zendeskArticleId, title);
            throw;
        }
    }

    /// <summary>
    /// Creates a new section in Zendesk Help Center
    /// </summary>
    /// <param name="name">Section name</param>
    /// <param name="categoryId">Category ID</param>
    /// <param name="parentSectionId">Parent section ID (null for top-level sections)</param>
    /// <param name="description">Optional section description</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Zendesk section ID</returns>
    /// <remarks>
    /// Note: parent_section_id is only writable for Zendesk Guide Enterprise customers.
    /// Creating nested sections (with parent_section_id) will fail on non-Enterprise plans.
    /// </remarks>
    public async Task<long> CreateSectionAsync(
        string name,
        long categoryId,
        long? parentSectionId,
        string? description,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = CreateAuthenticatedClient();
            var requestUri = $"api/v2/help_center/categories/{categoryId}/sections.json";

            // Build section object dynamically to omit null values
            var sectionProperties = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["locale"] = _settings.Locale
            };

            // Only include parent_section_id if it has a value
            if (parentSectionId.HasValue)
            {
                sectionProperties["parent_section_id"] = parentSectionId.Value;
            }

            // Only include description if it has a value
            if (!string.IsNullOrWhiteSpace(description))
            {
                sectionProperties["description"] = description;
            }

            var sectionData = new { section = sectionProperties };

            var jsonContent = JsonSerializer.Serialize(sectionData, new JsonSerializerOptions 
            { 
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull 
            });
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            _logger.LogInformation("Creating Zendesk section: {Name} (categoryId: {CategoryId}, parentSectionId: {ParentSectionId})",
                name, categoryId, parentSectionId);
            _logger.LogInformation("Request body: {Body}", jsonContent);

            var response = await httpClient.PostAsync(requestUri, content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Failed to create Zendesk section. Status: {StatusCode}, Response: {Response}",
                    response.StatusCode, errorContent);

                throw new HttpRequestException($"Zendesk API returned {response.StatusCode}: {errorContent}");
            }

            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            var sectionResponse = JsonSerializer.Deserialize<JsonElement>(responseContent, _jsonOptions);

            if (!sectionResponse.TryGetProperty("section", out var section) ||
                !section.TryGetProperty("id", out var idElement))
            {
                throw new InvalidOperationException("Failed to deserialize Zendesk section response");
            }

            var sectionId = idElement.GetInt64();
            _logger.LogInformation("Successfully created Zendesk section {SectionId}: {Name}", sectionId, name);

            return sectionId;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating Zendesk section: {Name}", name);
            throw;
        }
    }

    /// <summary>
    /// Moves an existing article to a different section in Zendesk
    /// </summary>
    /// <param name="zendeskArticleId">Zendesk article ID</param>
    /// <param name="targetSectionId">Target section ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    public async Task MoveArticleToSectionAsync(
        string zendeskArticleId,
        long targetSectionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = CreateAuthenticatedClient();
            var requestUri = $"api/v2/help_center/articles/{zendeskArticleId}";

            var updateData = new
            {
                article = new
                {
                    section_id = targetSectionId
                }
            };

            var jsonContent = JsonSerializer.Serialize(updateData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            _logger.LogInformation("Moving Zendesk article {ArticleId} to section {SectionId}",
                zendeskArticleId, targetSectionId);

            var response = await httpClient.PutAsync(requestUri, content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Failed to move Zendesk article {ArticleId}. Status: {StatusCode}, Response: {Response}",
                    zendeskArticleId, response.StatusCode, errorContent);

                throw new HttpRequestException($"Zendesk API returned {response.StatusCode}: {errorContent}");
            }

            _logger.LogInformation("Successfully moved Zendesk article {ArticleId} to section {SectionId}",
                zendeskArticleId, targetSectionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving Zendesk article {ArticleId} to section {SectionId}",
                zendeskArticleId, targetSectionId);
            throw;
        }
    }

    /// <summary>
    /// Moves a Zendesk section to a different parent section
    /// </summary>
    /// <param name="zendeskSectionId">Zendesk section ID</param>
    /// <param name="newParentSectionId">New parent section ID (null for root level)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <remarks>
    /// Note: parent_section_id is only writable for Zendesk Guide Enterprise customers.
    /// This method will fail with a 403 or 422 error on non-Enterprise plans.
    /// See: https://developer.zendesk.com/api-reference/help_center/help-center-api/sections/
    /// </remarks>
    public async Task MoveSectionToParentAsync(
        long zendeskSectionId,
        long? newParentSectionId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = CreateAuthenticatedClient();
            var requestUri = $"api/v2/help_center/sections/{zendeskSectionId}.json";

            var updateData = new
            {
                section = new
                {
                    parent_section_id = newParentSectionId
                }
            };

            var jsonContent = JsonSerializer.Serialize(updateData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            _logger.LogInformation("Moving Zendesk section {SectionId} to parent section {ParentSectionId}",
                zendeskSectionId, newParentSectionId);

            var response = await httpClient.PutAsync(requestUri, content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
                _logger.LogError("Failed to move Zendesk section {SectionId}. Status: {StatusCode}, Response: {Response}",
                    zendeskSectionId, response.StatusCode, errorContent);

                throw new HttpRequestException($"Zendesk API returned {response.StatusCode}: {errorContent}");
            }

            _logger.LogInformation("Successfully moved Zendesk section {SectionId} to parent section {ParentSectionId}",
                zendeskSectionId, newParentSectionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving Zendesk section {SectionId} to parent section {ParentSectionId}",
                zendeskSectionId, newParentSectionId);
            throw;
        }
    }

    /// <summary>
    /// Syncs an article to Zendesk with recursive parent section creation
    /// </summary>
    /// <param name="articleId">ID of the article to sync</param>
    /// <param name="cancellationToken">Cancellation token</param>
    public async Task SyncArticleAsync(Guid articleId, CancellationToken cancellationToken = default)
    {
        // Reset visited set for each top-level call
        _visitedArticles.Clear();
        await SyncArticleRecursiveAsync(articleId, cancellationToken, depth: 0);
    }

    /// <summary>
    /// Internal recursive implementation of article sync
    /// </summary>
    private async Task SyncArticleRecursiveAsync(
        Guid articleId,
        CancellationToken cancellationToken,
        int depth)
    {
        // Check recursion depth
        if (depth > MaxRecursionDepth)
        {
            _logger.LogError("Max recursion depth {MaxDepth} exceeded for article {ArticleId}", 
                MaxRecursionDepth, articleId);
            throw new InvalidOperationException($"Max recursion depth of {MaxRecursionDepth} exceeded");
        }

        // Check for circular references
        if (_visitedArticles.Contains(articleId))
        {
            _logger.LogWarning("Circular reference detected for article {ArticleId}. Skipping.", articleId);
            return;
        }

        _visitedArticles.Add(articleId);

        _logger.LogInformation("Starting sync for article {ArticleId} (depth: {Depth})", articleId, depth);

        // Load article with navigation properties
        var article = await _articleRepository.Query()
            .Include(a => a.ParentArticle)
            .Include(a => a.ChildArticles)
            .FirstOrDefaultAsync(a => a.Id == articleId, cancellationToken);

        if (article == null)
        {
            _logger.LogWarning("Article {ArticleId} not found", articleId);
            return;
        }

        // Verify article has required content
        if (string.IsNullOrWhiteSpace(article.Title))
        {
            _logger.LogWarning("Article {ArticleId} has no title. Skipping sync.", articleId);
            return;
        }

        // Determine parent section ID
        long parentSectionId;
        if (article.ParentArticleId == null)
        {
            // Root article - use configured root section
            parentSectionId = _settings.SectionId;
            _logger.LogInformation("Article {ArticleId} has no parent, using root section {SectionId}", 
                articleId, parentSectionId);
        }
        else
        {
            // Has parent - recursively sync parent first to ensure it exists as a section
            _logger.LogInformation("Article {ArticleId} has parent {ParentId}, syncing parent first", 
                articleId, article.ParentArticleId);
            
            await SyncArticleRecursiveAsync(article.ParentArticleId.Value, cancellationToken, depth + 1);

            // Reload parent to get updated ZendeskSectionId
            var parent = await _articleRepository.Query()
                .FirstOrDefaultAsync(a => a.Id == article.ParentArticleId.Value, cancellationToken);

            if (parent?.ZendeskSectionId != null)
            {
                parentSectionId = parent.ZendeskSectionId.Value;
                _logger.LogInformation("Using parent section {SectionId} for article {ArticleId}", 
                    parentSectionId, articleId);
            }
            else
            {
                // Parent didn't get a section (shouldn't happen) - fallback
                _logger.LogWarning("Parent article {ParentId} has no ZendeskSectionId, using root section", 
                    article.ParentArticleId);
                parentSectionId = _settings.SectionId;
            }
        }

        // Determine if this article should be a Section or an Article
        bool hasChildren = article.ChildArticles.Any();

        if (hasChildren)
        {
            // This article has children → sync as Zendesk Section
            _logger.LogInformation("Article {ArticleId} has children, syncing as section", articleId);
            await SyncAsSectionAsync(article, parentSectionId, cancellationToken);
        }
        else
        {
            // This is a leaf article → sync as Zendesk Article
            _logger.LogInformation("Article {ArticleId} is a leaf, syncing as article", articleId);
            await SyncAsArticleAsync(article, parentSectionId, cancellationToken);
        }
    }

    /// <summary>
    /// Syncs an article as a Zendesk Section (for parent articles with children)
    /// </summary>
    private async Task SyncAsSectionAsync(
        Article article,
        long parentSectionId,
        CancellationToken cancellationToken)
    {
        if (article.ZendeskSectionId == null)
        {
            // Create new section in Zendesk
            _logger.LogInformation("Creating Zendesk section for article {ArticleId}: {Title}", 
                article.Id, article.Title);

            var description = article.Summary ?? 
                              (article.Content?.Length > 200 ? article.Content.Substring(0, 200) : article.Content);

            var sectionId = await CreateSectionAsync(
                name: article.Title,
                categoryId: _settings.CategoryId,
                parentSectionId: parentSectionId,
                description: description,
                cancellationToken);

            article.ZendeskSectionId = sectionId;
            article.LastSyncedToZendeskAt = DateTimeOffset.UtcNow;
            article.LastSyncedZendeskSectionId = parentSectionId;

            // Save to database immediately so children can reference it
            await _unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Created Zendesk section {SectionId} for article {ArticleId}", 
                sectionId, article.Id);
        }
        else
        {
            // Section already exists
            _logger.LogInformation("Section already exists for article {ArticleId}: {SectionId}", 
                article.Id, article.ZendeskSectionId);

            // Check if parent section changed (article moved in hierarchy)
            if (article.LastSyncedZendeskSectionId.HasValue && 
                article.LastSyncedZendeskSectionId.Value != parentSectionId)
            {
                _logger.LogInformation("Section parent changed from {OldSection} to {NewSection}, moving section in Zendesk", 
                    article.LastSyncedZendeskSectionId, parentSectionId);
                
                await MoveSectionToParentAsync(
                    article.ZendeskSectionId.Value,
                    parentSectionId,
                    cancellationToken);
            }

            article.LastSyncedToZendeskAt = DateTimeOffset.UtcNow;
            article.LastSyncedZendeskSectionId = parentSectionId;
        }
    }

    /// <summary>
    /// Syncs an article as a Zendesk Article (for leaf articles without children)
    /// </summary>
    private async Task SyncAsArticleAsync(
        Article article,
        long parentSectionId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(article.ZendeskArticleId))
        {
            // Create new article in Zendesk
            _logger.LogInformation("Creating Zendesk article for {ArticleId}: {Title}", 
                article.Id, article.Title);

            var zendeskArticleId = await CreateArticleAsync(
                title: article.Title,
                body: article.Content,
                sectionId: parentSectionId,
                cancellationToken);

            article.ZendeskArticleId = zendeskArticleId;
            article.LastSyncedToZendeskAt = DateTimeOffset.UtcNow;
            article.LastSyncedZendeskSectionId = parentSectionId;

            _logger.LogInformation("Created Zendesk article {ZendeskArticleId} for article {ArticleId}", 
                zendeskArticleId, article.Id);
        }
        else
        {
            // Update existing article
            _logger.LogInformation("Updating Zendesk article {ZendeskArticleId}: {Title}", 
                article.ZendeskArticleId, article.Title);

            // Check if article moved to different section
            if (article.LastSyncedZendeskSectionId.HasValue && 
                article.LastSyncedZendeskSectionId.Value != parentSectionId)
            {
                _logger.LogInformation("Article moved from section {OldSection} to {NewSection}", 
                    article.LastSyncedZendeskSectionId, parentSectionId);
                
                await MoveArticleToSectionAsync(
                    article.ZendeskArticleId,
                    parentSectionId,
                    cancellationToken);
            }

            await UpdateArticleAsync(
                article.ZendeskArticleId,
                article.Title,
                article.Content,
                cancellationToken);

            article.LastSyncedToZendeskAt = DateTimeOffset.UtcNow;
            article.LastSyncedZendeskSectionId = parentSectionId;

            _logger.LogInformation("Updated Zendesk article {ZendeskArticleId}", article.ZendeskArticleId);
        }
    }
}
