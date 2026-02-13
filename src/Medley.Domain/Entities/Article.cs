using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Medley.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Medley.Domain.Entities;

/// <summary>
/// Composed document built from Fragments
/// </summary>
public class Article : BusinessEntity
{
    [MaxLength(200)]
    public required string Title { get; set; }

    [MaxLength(1000)]
    public string? Summary { get; set; }

    public string? Content { get; set; }

    /// <summary>
    /// JSON-serialized metadata from Knowledge Builder import
    /// </summary>
    public string? Metadata { get; set; }

    public ArticleStatus Status { get; set; } = ArticleStatus.Draft;

    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// Zendesk article ID for synced articles
    /// </summary>
    [MaxLength(100)]
    public string? ZendeskArticleId { get; set; }

    /// <summary>
    /// Timestamp when article was last successfully synced to Zendesk
    /// </summary>
    public DateTimeOffset? LastSyncedToZendeskAt { get; set; }

    /// <summary>
    /// Zendesk section ID when this article is synced as a Section (has children)
    /// Null for leaf articles that sync as Articles
    /// </summary>
    public long? ZendeskSectionId { get; set; }

    /// <summary>
    /// Tracks the last known parent section ID for this article/section in Zendesk
    /// Used to detect hierarchy moves requiring updates
    /// </summary>
    public long? LastSyncedZendeskSectionId { get; set; }
    
    /// <summary>
    /// User who created this article
    /// </summary>
    public Guid? CreatedById { get; set; }

    /// <summary>
    /// Navigation property to the user who created this article
    /// </summary>
    [ForeignKey(nameof(CreatedById))]
    [DeleteBehavior(DeleteBehavior.SetNull)]
    public virtual User? CreatedBy { get; set; }
    
    /// <summary>
    /// Parent article ID for nested/hierarchical articles (null for root-level articles)
    /// </summary>
    public Guid? ParentArticleId { get; set; }

    /// <summary>
    /// Navigation property to parent article
    /// </summary>
    public virtual Article? ParentArticle { get; set; }

    /// <summary>
    /// Foreign key to ArticleType
    /// </summary>
    public Guid? ArticleTypeId { get; set; }

    /// <summary>
    /// Navigation property to ArticleType
    /// </summary>
    [ForeignKey(nameof(ArticleTypeId))]
    public virtual ArticleType? ArticleType { get; set; }

    /// <summary>
    /// ID of the currently running conversation (if any)
    /// </summary>
    public Guid? CurrentConversationId { get; set; }

    /// <summary>
    /// Navigation property to the current conversation
    /// </summary>
    [ForeignKey(nameof(CurrentConversationId))]
    public virtual ChatConversation? CurrentConversation { get; set; }

    /// <summary>
    /// User currently assigned to this article
    /// </summary>
    public Guid? AssignedUserId { get; set; }

    /// <summary>
    /// Navigation property to the assigned user
    /// </summary>
    [ForeignKey(nameof(AssignedUserId))]
    [DeleteBehavior(DeleteBehavior.SetNull)]
    public virtual User? AssignedUser { get; set; }

    /// <summary>
    /// ID of the current User version (most recent user edit)
    /// </summary>
    public Guid? CurrentVersionId { get; set; }

    /// <summary>
    /// Navigation property to the current version
    /// </summary>
    [ForeignKey(nameof(CurrentVersionId))]
    [DeleteBehavior(DeleteBehavior.SetNull)]
    public virtual ArticleVersion? CurrentVersion { get; set; }

    /// <summary>
    /// ID of the current active plan (Draft or InProgress)
    /// </summary>
    public Guid? CurrentPlanId { get; set; }

    /// <summary>
    /// Navigation property to the current plan
    /// </summary>
    [ForeignKey(nameof(CurrentPlanId))]
    [DeleteBehavior(DeleteBehavior.SetNull)]
    public virtual Plan? CurrentPlan { get; set; }

    
    /// <summary>
    /// Navigation property to child articles
    /// </summary>
    public virtual ICollection<Article> ChildArticles { get; set; } = new List<Article>();
    
    /// <summary>
    /// Knowledge units referenced by this article
    /// </summary>
    public virtual ICollection<KnowledgeUnit> KnowledgeUnits { get; set; } = new List<KnowledgeUnit>();
    
    /// <summary>
    /// Chat conversations about this article
    /// </summary>
    public virtual ICollection<ChatConversation> ChatConversations { get; set; } = new List<ChatConversation>();
    
    /// <summary>
    /// Improvement plans for this article
    /// </summary>
    public virtual ICollection<Plan> Plans { get; set; } = new List<Plan>();
}