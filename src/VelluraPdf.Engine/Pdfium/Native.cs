using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

// Minimale P/Invoke-Schicht für die PDFium-C-API (public/fpdfview.h, fpdf_edit.h, fpdf_text.h, fpdf_doc.h,
// fpdf_ppo.h, fpdf_save.h). C-"unsigned long" ist plattformabhängig (Windows 32 Bit) -> CULong.

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FPDF_FILEACCESS
{
    public CULong FileLen;
    public delegate* unmanaged[Cdecl]<nint, CULong, byte*, CULong, int> GetBlock;
    public nint Param;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FPDF_FILEWRITE
{
    public int Version;
    public delegate* unmanaged[Cdecl]<FPDF_FILEWRITE*, void*, CULong, int> WriteBlock;
}

/// <summary>FPDF_FILEWRITE plus Kontextzeiger direkt dahinter (PDFium übergibt nur pThis).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FileWriteWithContext
{
    public FPDF_FILEWRITE Base;
    public nint Handle;
}

internal static unsafe partial class Native
{
    private const string Lib = "pdfium";

    public const int FPDF_ERR_SUCCESS = 0, FPDF_ERR_UNKNOWN = 1, FPDF_ERR_FILE = 2, FPDF_ERR_FORMAT = 3,
        FPDF_ERR_PASSWORD = 4, FPDF_ERR_SECURITY = 5, FPDF_ERR_PAGE = 6;
    public const int FPDFBitmap_BGRx = 3, FPDFBitmap_BGRA = 4;
    public const int FPDF_ANNOT = 0x01, FPDF_GRAYSCALE = 0x08, FPDF_PRINTING = 0x800;
    public const uint FPDF_NO_INCREMENTAL = 2, FPDF_REMOVE_SECURITY = 3;
    public const int FLAT_NORMALDISPLAY = 0, FLAT_PRINT = 1, FLATTEN_FAIL = 0;

    [LibraryImport(Lib)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Lib)] public static partial CULong FPDF_GetLastError();

    [LibraryImport(Lib)] public static partial nint FPDF_LoadCustomDocument(FPDF_FILEACCESS* access, byte* password);
    [LibraryImport(Lib)] public static partial nint FPDF_LoadMemDocument64(void* data, nuint size, byte* password);
    [LibraryImport(Lib)] public static partial nint FPDF_CreateNewDocument();
    [LibraryImport(Lib)] public static partial void FPDF_CloseDocument(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageCount(nint doc);
    [LibraryImport(Lib)] public static partial int FPDF_GetSecurityHandlerRevision(nint doc);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetDocUserPermissions(nint doc);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetDocPermissions(nint doc);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial CULong FPDF_GetMetaText(nint doc, string tag, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDF_GetFileVersion(nint doc, int* version);

    [LibraryImport(Lib)] public static partial nint FPDF_LoadPage(nint doc, int index);
    [LibraryImport(Lib)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageWidthF(nint page);
    [LibraryImport(Lib)] public static partial float FPDF_GetPageHeightF(nint page);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetRotation(nint page);
    [LibraryImport(Lib)] public static partial void FPDFPage_SetRotation(nint page, int rotate);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetCropBox(nint page, float* left, float* bottom, float* right, float* top);
    [LibraryImport(Lib)] public static partial void FPDFPage_SetCropBox(nint page, float left, float bottom, float right, float top);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetMediaBox(nint page, float* left, float* bottom, float* right, float* top);
    [LibraryImport(Lib)] public static partial int FPDF_GetPageBoundingBox(nint page, FS_RECTF* rect);

    [LibraryImport(Lib)] public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Lib)] public static partial void FPDFBitmap_Destroy(nint bitmap);
    [LibraryImport(Lib)] public static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [LibraryImport(Lib)] public static partial int FPDFPage_Flatten(nint page, int flag);
    /// <summary>Nur in Windows-Builds von PDFium vorhanden (GDI).</summary>
    [LibraryImport(Lib)] public static partial void FPDF_RenderPage(nint hdc, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [LibraryImport(Lib)] public static partial int FPDF_PageToDevice(nint page, int startX, int startY, int sizeX, int sizeY, int rotate, double pageX, double pageY, int* deviceX, int* deviceY);

    [LibraryImport(Lib)] public static partial nint FPDFText_LoadPage(nint page);
    [LibraryImport(Lib)] public static partial void FPDFText_ClosePage(nint textPage);
    [LibraryImport(Lib)] public static partial nint FPDFText_FindStart(nint textPage, char* findWhat, CULong flags, int startIndex);
    [LibraryImport(Lib)] public static partial int FPDFText_FindNext(nint handle);
    [LibraryImport(Lib)] public static partial int FPDFText_GetSchResultIndex(nint handle);
    [LibraryImport(Lib)] public static partial int FPDFText_GetSchCount(nint handle);
    [LibraryImport(Lib)] public static partial void FPDFText_FindClose(nint handle);
    [LibraryImport(Lib)] public static partial int FPDFText_CountRects(nint textPage, int start, int count);
    [LibraryImport(Lib)] public static partial int FPDFText_GetRect(nint textPage, int index, double* left, double* top, double* right, double* bottom);

    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetFirstChild(nint doc, nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetNextSibling(nint doc, nint bookmark);
    [LibraryImport(Lib)] public static partial CULong FPDF_GetPageLabel(nint doc, int pageIndex, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial CULong FPDFBookmark_GetTitle(nint bookmark, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetDest(nint doc, nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFBookmark_GetAction(nint bookmark);
    [LibraryImport(Lib)] public static partial nint FPDFAction_GetDest(nint doc, nint action);
    [LibraryImport(Lib)] public static partial int FPDFDest_GetDestPageIndex(nint doc, nint dest);
    public const uint PDFACTION_GOTO = 1, PDFACTION_URI = 3;
    [LibraryImport(Lib)] public static partial CULong FPDFAction_GetType(nint action);
    [LibraryImport(Lib)] public static partial CULong FPDFAction_GetURIPath(nint doc, nint action, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFLink_Enumerate(nint page, int* startPos, nint* linkAnnot);
    [LibraryImport(Lib)] public static partial int FPDFLink_GetAnnotRect(nint linkAnnot, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial nint FPDFLink_GetDest(nint doc, nint link);
    [LibraryImport(Lib)] public static partial nint FPDFLink_GetAction(nint link);
    [LibraryImport(Lib)] public static partial nint FPDFAnnot_GetLink(nint annot);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial int FPDFAnnot_SetURI(nint annot, string uri);
    [LibraryImport(Lib)] public static partial nint FPDFLink_LoadWebLinks(nint textPage);
    [LibraryImport(Lib)] public static partial int FPDFLink_CountWebLinks(nint webLinks);
    [LibraryImport(Lib)] public static partial int FPDFLink_GetURL(nint webLinks, int index, char* buffer, int count);
    [LibraryImport(Lib)] public static partial int FPDFLink_CountRects(nint webLinks, int index);
    [LibraryImport(Lib)] public static partial int FPDFLink_GetRect(nint webLinks, int index, int rect, double* left, double* top, double* right, double* bottom);
    [LibraryImport(Lib)] public static partial void FPDFLink_CloseWebLinks(nint webLinks);
    [LibraryImport(Lib)] public static partial int FPDFDest_GetLocationInPage(nint dest, int* hasX, int* hasY, int* hasZoom, float* x, float* y, float* zoom);

    [LibraryImport(Lib)] public static partial void FPDFPage_Delete(nint doc, int index);
    [LibraryImport(Lib)] public static partial int FPDF_MovePages(nint doc, int* indices, CULong length, int destIndex);
    [LibraryImport(Lib)] public static partial int FPDF_ImportPagesByIndex(nint dest, nint src, int* indices, CULong length, int index);
    [LibraryImport(Lib)] public static partial int FPDF_SaveAsCopy(nint doc, FPDF_FILEWRITE* fileWrite, uint flags);
    [LibraryImport(Lib)] public static partial int FPDF_DeviceToPage(nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int deviceX, int deviceY, double* pageX, double* pageY);
    [LibraryImport(Lib)] public static partial int FPDFText_GetCharIndexAtPos(nint textPage, double x, double y, double xTolerance, double yTolerance);
    [LibraryImport(Lib)] public static partial int FPDFText_CountChars(nint textPage);
    [LibraryImport(Lib)] public static partial int FPDFText_GetText(nint textPage, int startIndex, int count, char* result);
    [LibraryImport(Lib)] public static partial int FPDFText_GetCharBox(nint textPage, int index, double* left, double* right, double* bottom, double* top);
    [LibraryImport(Lib)] public static partial double FPDFText_GetFontSize(nint textPage, int index);
    [LibraryImport(Lib)] public static partial int FPDFText_GetFontWeight(nint textPage, int index);
    [LibraryImport(Lib)] public static partial CULong FPDFText_GetFontInfo(nint textPage, int index, byte* buffer, CULong length, int* flags);
    [LibraryImport(Lib)] public static partial int FPDFText_GetMatrix(nint textPage, int index, FS_MATRIX* matrix);

    // ------------------------------------------------------------------ fpdf_annot.h
    public const int FPDF_ANNOT_TEXT = 1, FPDF_ANNOT_LINK = 2, FPDF_ANNOT_FREETEXT = 3, FPDF_ANNOT_LINE = 4, FPDF_ANNOT_SQUARE = 5,
        FPDF_ANNOT_CIRCLE = 6, FPDF_ANNOT_POLYGON = 7, FPDF_ANNOT_POLYLINE = 8, FPDF_ANNOT_HIGHLIGHT = 9, FPDF_ANNOT_UNDERLINE = 10,
        FPDF_ANNOT_SQUIGGLY = 11, FPDF_ANNOT_STRIKEOUT = 12, FPDF_ANNOT_STAMP = 13, FPDF_ANNOT_CARET = 14, FPDF_ANNOT_INK = 15,
        FPDF_ANNOT_POPUP = 16, FPDF_ANNOT_FILEATTACHMENT = 17;
    public const int FPDF_ANNOT_FLAG_HIDDEN = 1 << 1, FPDF_ANNOT_FLAG_PRINT = 1 << 2;
    public const int COLORTYPE_Color = 0, COLORTYPE_Interior = 1;

    [LibraryImport(Lib)] public static partial nint FPDFPage_CreateAnnot(nint page, int subtype);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetAnnotCount(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFPage_GetAnnot(nint page, int index);
    [LibraryImport(Lib)] public static partial void FPDFPage_CloseAnnot(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFPage_RemoveAnnot(nint page, int index);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetSubtype(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetColor(nint annot, int type, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetColor(nint annot, int type, uint* r, uint* g, uint* b, uint* a);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_AppendAttachmentPoints(nint annot, FS_QUADPOINTSF* quad);
    [LibraryImport(Lib)] public static partial nuint FPDFAnnot_CountAttachmentPoints(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetAttachmentPoints(nint annot, nuint index, FS_QUADPOINTSF* quad);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetRect(nint annot, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetRect(nint annot, FS_RECTF* rect);
    [LibraryImport(Lib)] public static partial int FPDFDoc_GetAttachmentCount(nint doc);
    [LibraryImport(Lib)] public static partial nint FPDFDoc_AddAttachment(nint doc, char* name);
    [LibraryImport(Lib)] public static partial nint FPDFDoc_GetAttachment(nint doc, int index);
    [LibraryImport(Lib)] public static partial int FPDFDoc_DeleteAttachment(nint doc, int index);
    [LibraryImport(Lib)] public static partial CULong FPDFAttachment_GetName(nint attachment, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAttachment_SetFile(nint attachment, nint doc, void* contents, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAttachment_GetFile(nint attachment, void* buffer, CULong length, CULong* outLength);
    [LibraryImport(Lib)] public static partial CULong FPDFAttachment_GetStringValue(nint attachment, byte* key, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetStringValue(nint annot, byte* key, char* value);
    [LibraryImport(Lib)] public static partial CULong FPDFAnnot_GetStringValue(nint annot, byte* key, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_AddInkStroke(nint annot, FS_POINTF* points, nuint count);
    [LibraryImport(Lib)] public static partial CULong FPDFAnnot_GetInkListCount(nint annot);
    [LibraryImport(Lib)] public static partial CULong FPDFAnnot_GetInkListPath(nint annot, CULong index, FS_POINTF* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetBorder(nint annot, float hRadius, float vRadius, float width);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetBorder(nint annot, float* hRadius, float* vRadius, float* width);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetFlags(nint annot, int flags);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFlags(nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_SetAP(nint annot, int mode, char* value);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_AppendObject(nint annot, nint obj);
    [LibraryImport(Lib)] public static partial nint FPDFPageObj_CreateNewPath(float x, float y);
    [LibraryImport(Lib)] public static partial int FPDFPath_LineTo(nint path, float x, float y);
    [LibraryImport(Lib)] public static partial int FPDFPath_BezierTo(nint path, float x1, float y1, float x2, float y2, float x3, float y3);
    [LibraryImport(Lib)] public static partial int FPDFPath_Close(nint path);
    [LibraryImport(Lib)] public static partial int FPDFPath_SetDrawMode(nint path, int fillMode, int stroke);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_SetStrokeColor(nint obj, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_SetStrokeWidth(nint obj, float width);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetNumberValue(nint annot, byte* key, float* value);
    [LibraryImport(Lib)] public static partial nint FPDFAnnot_GetLinkedAnnot(nint annot, byte* key);
    [LibraryImport(Lib)] public static partial int FPDFPage_GetAnnotIndex(nint page, nint annot);

    // ------------------------------------------------------------------ fpdf_edit.h
    [LibraryImport(Lib)] public static partial nint FPDFPageObj_NewTextObj(nint doc, byte* font, float size);
    [LibraryImport(Lib)] public static partial int FPDFText_SetText(nint textObj, char* text);
    public const int FPDF_TEXTRENDERMODE_INVISIBLE = 3;
    [LibraryImport(Lib)] public static partial int FPDFTextObj_SetTextRenderMode(nint textObj, int mode);
    [LibraryImport(Lib)] public static partial void FPDFPageObj_Transform(nint obj, double a, double b, double c, double d, double e, double f);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_SetFillColor(nint obj, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_GetBounds(nint obj, float* left, float* bottom, float* right, float* top);
    [LibraryImport(Lib)] public static partial void FPDFPageObj_Destroy(nint obj);
    [LibraryImport(Lib)] public static partial void FPDFPage_InsertObject(nint page, nint obj);
    [LibraryImport(Lib)] public static partial int FPDFPage_RemoveObject(nint page, nint obj);
    [LibraryImport(Lib)] public static partial int FPDFPage_CountObjects(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFPage_GetObject(nint page, int index);
    [LibraryImport(Lib)] public static partial int FPDFPage_GenerateContent(nint page);
    [LibraryImport(Lib)] public static partial nint FPDFPageObj_NewImageObj(nint doc);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_LoadJpegFileInline(nint* pages, int count, nint imageObj, FPDF_FILEACCESS* fileAccess);
    [LibraryImport(Lib)] public static partial nint FPDFPage_New(nint doc, int pageIndex, double width, double height);
    [LibraryImport(Lib)] public static partial nint FPDF_NewXObjectFromPage(nint destDoc, nint srcDoc, int srcPageIndex);
    [LibraryImport(Lib)] public static partial void FPDF_CloseXObject(nint xobject);
    [LibraryImport(Lib)] public static partial nint FPDF_NewFormObjectFromXObject(nint xobject);
    [LibraryImport(Lib)] public static partial nint FPDFPageObj_CreateNewRect(float x, float y, float w, float h);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_SetBitmap(nint* pages, int count, nint imageObj, nint bitmap);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_SetMatrix(nint imageObj, double a, double b, double c, double d, double e, double f);
    public const int FPDF_PAGEOBJ_IMAGE = 3, FPDF_PAGEOBJ_FORM = 5;
    [LibraryImport(Lib)] public static partial int FPDFPageObj_GetType(nint obj);
    [LibraryImport(Lib)] public static partial int FPDFPageObj_GetMatrix(nint obj, FS_MATRIX* matrix);
    [LibraryImport(Lib)] public static partial int FPDFFormObj_CountObjects(nint form);
    [LibraryImport(Lib)] public static partial nint FPDFFormObj_GetObject(nint form, CULong index);
    [LibraryImport(Lib)] public static partial CULong FPDFImageObj_GetImageDataRaw(nint imageObj, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial nint FPDFImageObj_GetBitmap(nint imageObj);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_GetImageFilterCount(nint imageObj);
    [LibraryImport(Lib)] public static partial CULong FPDFImageObj_GetImageFilter(nint imageObj, int index, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_GetImageMetadata(nint imageObj, nint page, FPDF_IMAGEOBJ_METADATA* metadata);
    [LibraryImport(Lib)] public static partial int FPDFImageObj_GetImagePixelSize(nint imageObj, uint* width, uint* height);
    public const int FPDFBitmap_Gray = 1, FPDFBitmap_BGR = 2;
    public const int FPDF_COLORSPACE_DEVICEGRAY = 1, FPDF_COLORSPACE_DEVICERGB = 2, FPDF_COLORSPACE_CALGRAY = 4, FPDF_COLORSPACE_CALRGB = 5, FPDF_COLORSPACE_ICCBASED = 7;
    [LibraryImport(Lib)] public static partial int FPDFBitmap_GetFormat(nint bitmap);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_GetWidth(nint bitmap);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_GetHeight(nint bitmap);
    [LibraryImport(Lib)] public static partial int FPDFBitmap_GetStride(nint bitmap);
    [LibraryImport(Lib)] public static partial void* FPDFBitmap_GetBuffer(nint bitmap);

    // ------------------------------------------------------------------ fpdf_signature.h
    [LibraryImport(Lib)] public static partial int FPDF_GetSignatureCount(nint doc);
    [LibraryImport(Lib)] public static partial nint FPDF_GetSignatureObject(nint doc, int index);
    [LibraryImport(Lib)] public static partial CULong FPDFSignatureObj_GetContents(nint signature, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial CULong FPDFSignatureObj_GetByteRange(nint signature, int* buffer, CULong length);
    [LibraryImport(Lib)] public static partial CULong FPDFSignatureObj_GetSubFilter(nint signature, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial CULong FPDFSignatureObj_GetReason(nint signature, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial CULong FPDFSignatureObj_GetTime(nint signature, void* buffer, CULong length);

    // ------------------------------------------------------------------ fpdf_formfill.h
    public const int FORMTYPE_NONE = 0;
    public const int FPDF_FORMFIELD_UNKNOWN = 0, FPDF_FORMFIELD_PUSHBUTTON = 1, FPDF_FORMFIELD_CHECKBOX = 2, FPDF_FORMFIELD_RADIOBUTTON = 3,
        FPDF_FORMFIELD_COMBOBOX = 4, FPDF_FORMFIELD_LISTBOX = 5, FPDF_FORMFIELD_TEXTFIELD = 6, FPDF_FORMFIELD_SIGNATURE = 7;
    public const int FPDF_ANNOT_WIDGET = 20;

    [LibraryImport(Lib)] public static partial int FPDF_GetFormType(nint doc);
    [LibraryImport(Lib)] public static partial nint FPDFDOC_InitFormFillEnvironment(nint doc, FPDF_FORMFILLINFO* info);
    [LibraryImport(Lib)] public static partial void FPDFDOC_ExitFormFillEnvironment(nint form);
    [LibraryImport(Lib)] public static partial void FORM_OnAfterLoadPage(nint page, nint form);
    [LibraryImport(Lib)] public static partial void FORM_OnBeforeClosePage(nint page, nint form);
    [LibraryImport(Lib)] public static partial int FORM_OnMouseMove(nint form, nint page, int modifier, double x, double y);
    [LibraryImport(Lib)] public static partial int FORM_OnLButtonDown(nint form, nint page, int modifier, double x, double y);
    [LibraryImport(Lib)] public static partial int FORM_OnLButtonUp(nint form, nint page, int modifier, double x, double y);
    [LibraryImport(Lib)] public static partial int FORM_OnLButtonDoubleClick(nint form, nint page, int modifier, double x, double y);
    [LibraryImport(Lib)] public static partial int FORM_OnKeyDown(nint form, nint page, int keyCode, int modifier);
    [LibraryImport(Lib)] public static partial int FORM_OnKeyUp(nint form, nint page, int keyCode, int modifier);
    [LibraryImport(Lib)] public static partial int FORM_OnChar(nint form, nint page, int ch, int modifier);
    [LibraryImport(Lib)] public static partial CULong FORM_GetSelectedText(nint form, nint page, void* buffer, CULong length);
    [LibraryImport(Lib)] public static partial void FORM_ReplaceSelection(nint form, nint page, char* text);
    [LibraryImport(Lib)] public static partial int FORM_SelectAllText(nint form, nint page);
    [LibraryImport(Lib)] public static partial int FORM_SetFocusedAnnot(nint form, nint annot);
    [LibraryImport(Lib)] public static partial int FORM_SetIndexSelected(nint form, nint page, int index, int selected);
    [LibraryImport(Lib)] public static partial int FORM_Undo(nint form, nint page);
    [LibraryImport(Lib)] public static partial int FORM_Redo(nint form, nint page);
    [LibraryImport(Lib)] public static partial int FORM_ForceToKillFocus(nint form);
    [LibraryImport(Lib)] public static partial int FORM_GetFocusedAnnot(nint form, int* pageIndex, nint* annot);
    [LibraryImport(Lib)] public static partial int FPDFPage_HasFormFieldAtPoint(nint form, nint page, double x, double y);
    [LibraryImport(Lib)] public static partial void FPDF_SetFormFieldHighlightColor(nint form, int fieldType, CULong color);
    [LibraryImport(Lib)] public static partial void FPDF_SetFormFieldHighlightAlpha(nint form, byte alpha);
    [LibraryImport(Lib)] public static partial void FPDF_FFLDraw(nint form, nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFormFieldType(nint form, nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFormFieldFlags(nint form, nint annot);
    [LibraryImport(Lib)] public static partial CULong FPDFAnnot_GetFormFieldName(nint form, nint annot, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial CULong FPDFAnnot_GetFormFieldValue(nint form, nint annot, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_IsChecked(nint form, nint annot);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetOptionCount(nint form, nint annot);
    [LibraryImport(Lib)] public static partial CULong FPDFAnnot_GetOptionLabel(nint form, nint annot, int index, char* buffer, CULong length);
    [LibraryImport(Lib)] public static partial int FPDFAnnot_GetFormControlCount(nint form, nint annot);
}

/// <summary>FPDF_FORMFILLINFO, Version 1 (fpdf_formfill.h). Nicht benötigte Rückrufe bleiben null – PDFium prüft das.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FPDF_FORMFILLINFO
{
    public int Version;
    public nint Release;
    public delegate* unmanaged[Cdecl]<FPDF_FORMFILLINFO*, nint, double, double, double, double, void> FFI_Invalidate;
    public nint FFI_OutputSelectedRect;
    public nint FFI_SetCursor;
    public nint FFI_SetTimer;
    public nint FFI_KillTimer;
    public nint FFI_GetLocalTime;
    public delegate* unmanaged[Cdecl]<FPDF_FORMFILLINFO*, void> FFI_OnChange;
    public nint FFI_GetPage;
    public nint FFI_GetCurrentPage;
    public nint FFI_GetRotation;
    public nint FFI_ExecuteNamedAction;
    public nint FFI_SetTextFieldFocus;
    public nint FFI_DoURIAction;
    public nint FFI_DoGoToAction;
    public nint JsPlatform;
}

/// <summary>FPDF_FORMFILLINFO plus Kontextzeiger direkt dahinter (PDFium übergibt nur pThis).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FormFillInfoWithContext
{
    public FPDF_FORMFILLINFO Base;
    public nint Handle;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FS_RECTF { public float Left, Top, Right, Bottom; }

[StructLayout(LayoutKind.Sequential)]
internal struct FS_MATRIX { public float A, B, C, D, E, F; }

internal struct FPDF_IMAGEOBJ_METADATA
{
    public uint Width, Height;
    public float HorizontalDpi, VerticalDpi;
    public uint BitsPerPixel;
    public int Colorspace;
    public int MarkedContentId;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FS_POINTF { public float X, Y; }

/// <summary>Viereck einer Textmarkierung: 1 = oben links, 2 = oben rechts, 3 = unten links, 4 = unten rechts.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct FS_QUADPOINTSF { public float X1, Y1, X2, Y2, X3, Y3, X4, Y4; }

/// <summary>Globale Serialisierung: PDFium ist nicht threadsicher (auch nicht über Dokumente hinweg).</summary>
internal static class Pdfium
{
    public static readonly Lock Sync = new();
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        lock (Sync)
        {
            if (_initialized) return;
            try
            {
                Native.FPDF_InitLibrary();
            }
            catch (DllNotFoundException e)
            {
                throw new PdfException(Strings.Pdf_LibraryMissing, e);
            }
            _initialized = true;
        }
    }

    public static int LastError() => (int)Native.FPDF_GetLastError().Value;
}

/// <summary>Liest ein PDF über einen FileStream ein (kein Pfad-Encoding-Problem, Datei bleibt ersetzbar).</summary>
internal sealed unsafe class StreamSource : IDisposable
{
    private readonly FileStream _stream;
    private GCHandle _handle;
    public FPDF_FILEACCESS* Access { get; private set; }

    /// <summary>
    /// Größte Datei, deren Länge PDFium übergeben werden kann: Die Länge ist ein C-<c>unsigned long</c> –
    /// unter Windows (auch 64 Bit) nur 32 Bit breit. Größere Dateien würden sonst still abgeschnitten.
    /// </summary>
    internal static readonly long MaxLength = sizeof(CULong) == 4 ? uint.MaxValue : long.MaxValue;

    internal static string TooLarge(long length) =>
        string.Format(Strings.Pdf_FileTooLarge, length / (1024.0 * 1024 * 1024), MaxLength / (1024.0 * 1024 * 1024));

    public StreamSource(FileStream stream)
    {
        if (stream.Length > MaxLength)
            throw new PdfOpenException(TooLarge(stream.Length));
        _stream = stream;
        _handle = GCHandle.Alloc(stream);
        Access = (FPDF_FILEACCESS*)NativeMemory.AllocZeroed((nuint)sizeof(FPDF_FILEACCESS));
        Access->FileLen = new CULong((nuint)stream.Length);
        Access->GetBlock = &GetBlock;
        Access->Param = GCHandle.ToIntPtr(_handle);
    }

    // Beide nur unter Pdfium.Sync aufrufen: GetBlock setzt die Position vor jedem Lesen selbst.
    public long Length => _stream.Length;

    public byte[] ReadAll()
    {
        var data = new byte[_stream.Length];
        _stream.Position = 0;
        _stream.ReadExactly(data);
        return data;
    }

    public void CopyTo(Stream target)
    {
        _stream.Position = 0;
        _stream.CopyTo(target);
    }

    /// <summary>Wie oft <paramref name="text"/> in der Datei steht (stückweise gelesen, auch für sehr große Dateien).</summary>
    public int Count(ReadOnlySpan<byte> text)
    {
        var buffer = new byte[1 << 20];
        int count = 0, kept = 0;
        _stream.Position = 0;
        for (int read; (read = _stream.Read(buffer, kept, buffer.Length - kept)) > 0;)
        {
            var part = buffer.AsSpan(0, kept + read);
            count += part.Count(text);
            kept = Math.Min(text.Length - 1, part.Length); // Fund über die Grenze hinweg nicht verpassen
            part[^kept..].CopyTo(buffer);
        }
        return count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBlock(nint param, CULong position, byte* buffer, CULong size)
    {
        try
        {
            var fs = (FileStream)GCHandle.FromIntPtr(param).Target!;
            fs.Position = (long)position.Value;
            var span = new Span<byte>(buffer, checked((int)size.Value));
            fs.ReadExactly(span);
            return 1;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (Access != null)
        {
            NativeMemory.Free(Access);
            Access = null;
        }
        if (_handle.IsAllocated) _handle.Free();
        _stream.Dispose();
    }
}

/// <summary>Schreibt ein Dokument über FPDF_SaveAsCopy in einen beliebigen Stream.</summary>
internal static unsafe class PdfStreamWriter
{
    public static void Save(nint doc, Stream target, uint flags = Native.FPDF_NO_INCREMENTAL)
    {
        var handle = GCHandle.Alloc(target);
        var fw = (FileWriteWithContext*)NativeMemory.AllocZeroed((nuint)sizeof(FileWriteWithContext));
        try
        {
            fw->Base.Version = 1;
            fw->Base.WriteBlock = &WriteBlock;
            fw->Handle = GCHandle.ToIntPtr(handle);
            if (Native.FPDF_SaveAsCopy(doc, &fw->Base, flags) == 0)
                throw new PdfSaveException(Strings.Pdf_SerializeFailed);
        }
        finally
        {
            NativeMemory.Free(fw);
            handle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int WriteBlock(FPDF_FILEWRITE* self, void* data, CULong size)
    {
        try
        {
            var ctx = (FileWriteWithContext*)self;
            var stream = (Stream)GCHandle.FromIntPtr(ctx->Handle).Target!;
            stream.Write(new ReadOnlySpan<byte>(data, checked((int)size.Value)));
            return 1;
        }
        catch
        {
            return 0;
        }
    }
}
