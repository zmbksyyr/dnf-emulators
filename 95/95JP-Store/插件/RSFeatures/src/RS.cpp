#include "pch.h"
#include "RS.h"
#include <OleAuto.h>
#include <cstring>
#include <new>

#if !defined(_M_IX86)
#error The original RS.dll ABI is Win32 (x86). Build the Win32 configuration.
#endif

namespace
{
    // Extracted from the original image, SHA-256:
    // 5269d40e0cf1770f90f9ed907d2a179e23e405d23f694c9454c0ed977a352000
    const CLSID ClassRS = { 0xa7cc2fdb, 0xeed7, 0x4fda, { 0x88, 0x0e, 0xc7, 0x62, 0x57, 0x0c, 0xc0, 0x05 } };
    const IID InterfaceManager = { 0x68e03e39, 0xa4c1, 0x4fe0, { 0x87, 0xc4, 0x22, 0xb0, 0x29, 0xdf, 0x3e, 0x4d } };
    const IID InterfaceSession = { 0x192751bf, 0x2639, 0x487d, { 0xb9, 0x7e, 0x67, 0xef, 0xff, 0xc6, 0x28, 0x22 } };
    const IID InterfaceProperties = { 0x2859856e, 0x8195, 0x406b, { 0x9e, 0x7e, 0x8f, 0x1d, 0x75, 0x47, 0x7e, 0x1a } };
    const IID InterfaceRichStatus = { 0x713af9a5, 0xe294, 0x4bd1, { 0x83, 0x01, 0xa3, 0x11, 0x94, 0x56, 0x1b, 0xb9 } };

    // Only slots actually called by the original are named. These are custom
    // COM methods, NOT calls to IDispatch::Invoke. VARIANTs are passed by value.
    template<typename Function>
    Function Method(void* object, unsigned slot)
    {
        return reinterpret_cast<Function>((*reinterpret_cast<void***>(object))[slot]);
    }

    HRESULT Query(void* object, REFIID iid, void** output)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, REFIID, void**)>(object, 0)(object, iid, output);
    }

    void Release(void* object)
    {
        Method<ULONG(STDMETHODCALLTYPE*)(void*)>(object, 2)(object);
    }

    HRESULT Next(void* manager, void* previous, void** session)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, void*, void**)>(manager, 4)(manager, previous, session);
    }

    HRESULT GetIdentity(void* session, VARIANT* value)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, VARIANT*)>(session, 7)(session, value);
    }

    HRESULT GetProperty(void* properties, VARIANT key, VARIANT* value)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, VARIANT, VARIANT*)>(properties, 8)(properties, key, value);
    }

    HRESULT GetService(void* session, VARIANT key, void** service)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, VARIANT, void**)>(session, 9)(session, key, service);
    }

    HRESULT SetProperty(void* properties, VARIANT key, VARIANT value)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, VARIANT, VARIANT)>(properties, 9)(properties, key, value);
    }

    HRESULT Execute(void* richStatus, LONG operation, VARIANT value, VARIANT* result)
    {
        return Method<HRESULT(STDMETHODCALLTYPE*)(void*, LONG, VARIANT, VARIANT*)>(richStatus, 8)(richStatus, operation, value, result);
    }

    class Variant : public VARIANT
    {
    public:
        Variant() { std::memset(static_cast<VARIANT*>(this), 0, sizeof(VARIANT)); }
        explicit Variant(const wchar_t* text) : Variant()
        {
            vt = VT_BSTR;
            bstrVal = SysAllocString(text);
            if (!bstrVal)
                throw std::bad_alloc();
        }
        ~Variant() { VariantClear(this); }
        Variant(const Variant&) = delete;
        Variant& operator=(const Variant&) = delete;
    };

    HRESULT Update(DWORD uin, LONG rsid, ULONG size, const void* data, bool put)
    {
        // Keep the original's HRESULT decisions and call ordering, including
        // CoUninitialize on failed CoInitialize and several unusual releases.
        HRESULT hr = CoInitialize(nullptr);
        if (FAILED(hr))
        {
            CoUninitialize();
            return hr;
        }

        void* manager = nullptr;
        hr = CoCreateInstance(ClassRS, nullptr, CLSCTX_LOCAL_SERVER, InterfaceManager, &manager);
        if (FAILED(hr))
        {
            CoUninitialize();
            return hr;
        }

        void* session = nullptr;
        void* previous = nullptr;
        void* sessionInterface = nullptr;
        unsigned attempt = 1;
        for (;;)
        {
            hr = Next(manager, previous, &session);
            if (previous)
                Release(previous);
            if (FAILED(hr) || !session)
            {
                CoUninitialize();
                return hr;
            }
            if (FAILED(Query(session, InterfaceSession, &sessionInterface)) || !sessionInterface)
            {
                Release(session);
                CoUninitialize();
                return S_OK;
            }

            Variant identity;
            hr = GetIdentity(sessionInterface, &identity);
            if (FAILED(hr))
            {
                Release(session);
                Release(sessionInterface);
                CoUninitialize();
                return S_OK;
            }

            if (identity.vt == VT_DISPATCH)
            {
                void* properties = nullptr;
                Query(identity.pdispVal, InterfaceProperties, &properties);
                Variant found;
                DWORD foundUin = 0;
                if (properties)
                {
                    // Original releases the QI reference BEFORE using the pointer.
                    // The identity VARIANT still owns its dispatch reference.
                    Release(properties);
                    {
                        Variant key(L"UUin");
                        GetProperty(properties, key, &found);
                    }
                    if (found.vt == VT_UI4)
                    {
                        foundUin = found.ulVal;
                    }
                    else
                    {
                        VariantClear(&found);
                        Variant key(L"Uin");
                        GetProperty(properties, key, &found);
                        if (found.vt == VT_I4)
                            foundUin = static_cast<DWORD>(found.lVal);
                    }
                }
                if (foundUin == uin)
                    break;
            }

            Release(sessionInterface);
            previous = session;
            sessionInterface = nullptr;
            session = nullptr;
            VariantClear(&identity);
            if (hr != S_OK)
                break;
            if (++attempt >= 100)
            {
                CoUninitialize();
                return E_FAIL;
            }
        }

        if (!sessionInterface)
        {
            // For a nonzero successful GetIdentity HRESULT, the original reaches
            // this branch with a null session and faults. Do not invent success.
            Release(session);
            CoUninitialize();
            return E_FAIL;
        }

        Variant richKey(L"RichStatus");
        void* richService = nullptr;
        hr = GetService(sessionInterface, richKey, &richService);
        if (FAILED(hr) || !richService)
        {
            Release(sessionInterface);
            Release(session);
            CoUninitialize();
            return hr;
        }

        void* rich = nullptr;
        Query(richService, InterfaceRichStatus, &rich);
        Variant propertyKey(L"Property");
        void* propertyService = nullptr;
        hr = GetService(sessionInterface, propertyKey, &propertyService);
        if (FAILED(hr))
        {
            Release(richService);
            Release(sessionInterface);
            Release(session);
            CoUninitialize();
            return hr;
        }

        void* properties = nullptr;
        hr = Query(propertyService, InterfaceProperties, &properties);
        if (hr != S_OK)
        {
            Release(propertyService);
            Release(richService);
            Release(sessionInterface);
            Release(session);
            VariantClear(&propertyKey);
            VariantClear(&richKey);
            CoUninitialize();
            return E_FAIL;
        }

        Variant id;
        id.vt = VT_I4;
        id.lVal = rsid;
        {
            Variant key(L"RSID");
            SetProperty(properties, key, id); // Original ignores this HRESULT.
        }
        VariantClear(&id);

        if (put)
        {
            SAFEARRAYBOUND bound = { size, 0 };
            // Deliberately VT_I1, NOT VT_UI1; confirmed at 0x100014B4.
            VARIANT source = {};
            source.vt = VT_ARRAY | VT_I1;
            source.parray = SafeArrayCreate(VT_I1, 1, &bound);
            if (data)
            {
                void* destination = nullptr;
                SafeArrayAccessData(source.parray, &destination);
                std::memcpy(destination, data, size);
                SafeArrayUnaccessData(source.parray);
            }
            Variant copy;
            const HRESULT copyResult = VariantCopy(&copy, &source);
            if (FAILED(copyResult))
                throw copyResult;
            Variant key(L"RSData");
            SetProperty(properties, key, copy); // Original ignores this HRESULT.
            // Original never clears source; retained for reference-count fidelity.
        }

        Variant dispatch;
        dispatch.vt = VT_DISPATCH;
        hr = Query(properties, IID_IDispatch, reinterpret_cast<void**>(&dispatch.pdispVal));
        if (hr == S_OK)
        {
            Variant result;
            hr = Execute(rich, put ? 1 : 2, dispatch, &result);
        }

        Release(rich);
        Release(properties);
        Release(propertyService);
        Release(richService);
        Release(sessionInterface);
        Release(session);
        CoUninitialize();
        return hr;
        // Original does not Release(manager). Do not silently change its lifetime.
    }
}

extern "C" HRESULT __cdecl PutRSInfo(DWORD uin, LONG rsid, ULONG size, const void* data)
{
    return Update(uin, rsid, size, data, true);
}

extern "C" HRESULT __cdecl PutRSInfo2(DWORD uin, LONG rsid, ULONG size, const void* data)
{
    return PutRSInfo(uin, rsid, size, data);
}

extern "C" HRESULT __cdecl ClearRSInfo(DWORD uin, LONG rsid)
{
    return Update(uin, rsid, 0, nullptr, false);
}

extern "C" HRESULT __cdecl ClearRSInfo2(DWORD uin, LONG rsid)
{
    return ClearRSInfo(uin, rsid);
}
