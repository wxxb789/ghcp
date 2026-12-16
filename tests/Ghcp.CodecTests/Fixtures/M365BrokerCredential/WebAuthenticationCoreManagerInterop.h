// Windows SDK 10.0.26100.0, um/WebAuthenticationCoreManagerInterop.h.
// Declaration at lines 89-90 and vtable entries at lines 115-155 (signatures omitted).
MIDL_INTERFACE("F4B8E804-811E-4436-B69C-44CB67B72084")
IWebAuthenticationCoreManagerInterop : public IInspectable

typedef struct IWebAuthenticationCoreManagerInteropVtbl
{
    DECLSPEC_XFGVIRT(IUnknown, QueryInterface)
    DECLSPEC_XFGVIRT(IUnknown, AddRef)
    DECLSPEC_XFGVIRT(IUnknown, Release)
    DECLSPEC_XFGVIRT(IInspectable, GetIids)
    DECLSPEC_XFGVIRT(IInspectable, GetRuntimeClassName)
    DECLSPEC_XFGVIRT(IInspectable, GetTrustLevel)
    DECLSPEC_XFGVIRT(IWebAuthenticationCoreManagerInterop, RequestTokenForWindowAsync)
    DECLSPEC_XFGVIRT(IWebAuthenticationCoreManagerInterop, RequestTokenWithWebAccountForWindowAsync)
} IWebAuthenticationCoreManagerInteropVtbl;
