// Dinlet'in Dosya Gezgini yardımcısı.
// Tek işi vardır: bir klasörün bağlam menüsü açılırken "içinde ses dosyası var mı" sorusunu yanıtlamak.
// Yoksa Dinlet öğeleri gizlenir. Dosyaların içini açmaz, hiçbir şey yazmaz, internete bağlanmaz.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shobjidl_core.h>
#include <shlwapi.h>
#include <new>
#include <string>
#include <vector>
#include <deque>

// {7C0B6B0E-5E0B-4C55-9B57-6D1B0C7F2D11}; Dinlet.exe içindeki ExplorerMenu.HelperId ile aynıdır.
static const CLSID HelperId = { 0x7c0b6b0e, 0x5e0b, 0x4c55, { 0x9b, 0x57, 0x6d, 0x1b, 0x0c, 0x7f, 0x2d, 0x11 } };
static const ULONGLONG BudgetMs = 300;  // menü bundan uzun bekletilmez
static long g_objects = 0;

// Uzantı listesini Dinlet yazar (".mp3;.flac;..."); böylece liste tek yerde, programın kendisinde durur.
static std::vector<std::wstring> ReadExtensions()
{
    wchar_t text[1024] = {};
    DWORD size = sizeof(text);
    std::vector<std::wstring> result;
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\Classes\\CLSID\\{7C0B6B0E-5E0B-4C55-9B57-6D1B0C7F2D11}",
        L"Uzantilar", RRF_RT_REG_SZ, nullptr, text, &size) != ERROR_SUCCESS) return result;
    std::wstring all(text);
    for (size_t start = 0; start < all.size();)
    {
        size_t end = all.find(L';', start);
        if (end == std::wstring::npos) end = all.size();
        if (end > start) result.push_back(all.substr(start, end - start));
        start = end + 1;
    }
    return result;
}

// Önce klasörün kendisine, sonra alt klasörlere bakar; ilk ses dosyasında durur.
// Süre dolarsa ya da klasör okunamazsa "var" denir: öğeyi boş yere göstermek, yanlışlıkla gizlemekten iyidir.
static bool HasAudio(const std::wstring& root, const std::vector<std::wstring>& extensions, ULONGLONG deadline)
{
    std::deque<std::wstring> folders{ root };
    bool first = true;
    while (!folders.empty())
    {
        std::wstring folder = std::move(folders.front());
        folders.pop_front();
        WIN32_FIND_DATAW found;
        HANDLE search = FindFirstFileExW((folder + L"\\*").c_str(), FindExInfoBasic, &found,
            FindExSearchNameMatch, nullptr, FIND_FIRST_EX_LARGE_FETCH);
        if (search == INVALID_HANDLE_VALUE)
        {
            if (first) return true;
            continue;
        }
        first = false;
        bool hit = false;
        do
        {
            if (found.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
            {
                // Bağlantılı klasörler atlanır; kendine dönen bağlantı sonsuz döngü yapmasın.
                if (!(found.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)
                    && wcscmp(found.cFileName, L".") != 0 && wcscmp(found.cFileName, L"..") != 0)
                    folders.push_back(folder + L"\\" + found.cFileName);
            }
            else
            {
                const wchar_t* extension = PathFindExtensionW(found.cFileName);
                for (const auto& e : extensions) if (_wcsicmp(extension, e.c_str()) == 0) { hit = true; break; }
            }
            if (GetTickCount64() > deadline) hit = true;
        } while (!hit && FindNextFileW(search, &found));
        FindClose(search);
        if (hit) return true;
    }
    return false;
}

class FolderState final : public IExplorerCommandState
{
    long _references = 1;
public:
    FolderState() { InterlockedIncrement(&g_objects); }
    ~FolderState() { InterlockedDecrement(&g_objects); }

    IFACEMETHODIMP QueryInterface(REFIID id, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (id != IID_IUnknown && id != __uuidof(IExplorerCommandState)) return E_NOINTERFACE;
        *result = static_cast<IExplorerCommandState*>(this);
        AddRef();
        return S_OK;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_references); }
    IFACEMETHODIMP_(ULONG) Release() override
    {
        long left = InterlockedDecrement(&_references);
        if (left == 0) delete this;
        return left;
    }

    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override
    {
        if (!state) return E_POINTER;
        *state = ECS_ENABLED;
        // Gezgin'in içinde çalışıyoruz: hiçbir hata dışarı sızmamalı.
        try
        {
            std::vector<std::wstring> extensions = ReadExtensions();
            DWORD count = 0;
            if (!items || extensions.empty() || FAILED(items->GetCount(&count))) return S_OK;
            ULONGLONG deadline = GetTickCount64() + BudgetMs;
            for (DWORD i = 0; i < count; i++)
            {
                IShellItem* item = nullptr;
                if (FAILED(items->GetItemAt(i, &item))) return S_OK;
                wchar_t* path = nullptr;
                HRESULT hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
                item->Release();
                if (FAILED(hr)) continue;
                std::wstring folder(path);
                CoTaskMemFree(path);
                if (HasAudio(folder, extensions, deadline)) return S_OK;
            }
            *state = ECS_HIDDEN;
        }
        catch (...) { *state = ECS_ENABLED; }
        return S_OK;
    }
};

class Factory final : public IClassFactory
{
public:
    IFACEMETHODIMP QueryInterface(REFIID id, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (id != IID_IUnknown && id != IID_IClassFactory) return E_NOINTERFACE;
        *result = static_cast<IClassFactory*>(this);
        return S_OK;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return 2; }
    IFACEMETHODIMP_(ULONG) Release() override { return 1; }
    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID id, void** result) override
    {
        if (!result) return E_POINTER;
        *result = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto* state = new (std::nothrow) FolderState();
        if (!state) return E_OUTOFMEMORY;
        HRESULT hr = state->QueryInterface(id, result);
        state->Release();
        return hr;
    }
    IFACEMETHODIMP LockServer(BOOL lock) override
    {
        if (lock) InterlockedIncrement(&g_objects); else InterlockedDecrement(&g_objects);
        return S_OK;
    }
};

static Factory g_factory;

STDAPI DllGetClassObject(REFCLSID id, REFIID interfaceId, void** result)
{
    if (id == HelperId) return g_factory.QueryInterface(interfaceId, result);
    if (result) *result = nullptr;
    return CLASS_E_CLASSNOTAVAILABLE;
}

STDAPI DllCanUnloadNow() { return g_objects == 0 ? S_OK : S_FALSE; }

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, void*)
{
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(module);
    return TRUE;
}
