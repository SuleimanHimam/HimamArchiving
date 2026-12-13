namespace Archiving.Application.Features.Documents;

/// <summary>Refusals the API tells apart: a document that is not there, and one that is there but not for the caller (QA 81).</summary>
public static class DocumentMessages
{
    public const string NotFound = "الوثيقة غير موجودة";
    public const string NoAccess = "لا تملك صلاحية الوصول لهذه الوثيقة";
}
