using Ghost.Core;
using Ghost.DXGI;
using Ghost.Win32;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using static Ghost.DXGI.DXGI;
using static Ghost.Win32.Windows;

namespace Ghost.Studio.Rendering;

/// <summary>
/// Same-adapter D3D11 bridge that synchronizes D3D12 shared textures via <c>ID3D11Fence</c>
/// (<c>OpenSharedFence</c> + <c>ID3D11DeviceContext4::Wait</c>) and performs a GPU-local VRAM copy into
/// <c>SHARED_NTHANDLE | SHARED_KEYEDMUTEX</c> textures consumable by Avalonia's ANGLE D3D11 compositor.
/// </summary>
internal sealed unsafe class D3D11KeyedMutexBridge : IDisposable
{
    private const uint D3D_DRIVER_TYPE_UNKNOWN = 0;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D_FEATURE_LEVEL_11_1 = 0xB100;
    private const uint D3D_FEATURE_LEVEL_11_0 = 0xB000;
    private const uint D3D11_SDK_VERSION = 7;

    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint D3D11_USAGE_DEFAULT = 0;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const uint D3D11_BIND_RENDER_TARGET = 0x20;
    private const uint D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX = 0x100;
    private const uint D3D11_RESOURCE_MISC_SHARED_NTHANDLE = 0x800;

    private static readonly Guid s_iidID3D11Device5 = new("8ffde202-a0e7-45df-9e01-e837801b5ea0");
    private static readonly Guid s_iidID3D11DeviceContext4 = new("917600da-f58c-4c33-98d8-3e15b390fa24");
    private static readonly Guid s_iidID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid s_iidID3D11Fence = new("affde9d1-1df7-4bb7-8a34-0f46251dab80");

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleDescCount;
        public uint SampleDescQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    /// <summary>
    /// Holds the D3D11-side opened D3D12 source texture and its companion keyed-mutex destination texture for one ring slot.
    /// </summary>
    public sealed class BridgeSlot : IDisposable
    {
        internal void* SrcTexture;
        internal void* DstTexture;
        internal IDXGIKeyedMutex* KeyedMutex;
        private bool _disposed;

        /// <summary>
        /// Gets the exported DXGI NT handle of the keyed-mutex texture for Avalonia <c>ImportImage</c>.
        /// </summary>
        public nint AvaloniaSharedNtHandle { get; internal set; }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (KeyedMutex != null)
            {
                KeyedMutex->Release();
                KeyedMutex = null;
            }

            if (DstTexture != null)
            {
                ReleaseCom(DstTexture);
                DstTexture = null;
            }

            if (SrcTexture != null)
            {
                ReleaseCom(SrcTexture);
                SrcTexture = null;
            }

            if (AvaloniaSharedNtHandle != 0)
            {
                _ = CloseHandle(new HANDLE((void*)AvaloniaSharedNtHandle));
                AvaloniaSharedNtHandle = 0;
            }
        }
    }

    private readonly Lock _contextLock = new Lock();
    private void* _device5;
    private void* _context4;
    private void* _sharedEngineFence;
    private bool _disposed;

    public D3D11KeyedMutexBridge(ulong? preferredAdapterLuid)
    {
        IDXGIFactory1* factory = null;
        IDXGIAdapter1* selectedAdapter = null;
        void* baseDevice = null;
        void* baseContext = null;

        try
        {
            var iidFactory = typeof(IDXGIFactory1).GUID;
            ThrowIfFailed(CreateDXGIFactory1(&iidFactory, (void**)&factory));

            for (uint i = 0; factory->EnumAdapters1(i, &selectedAdapter).SUCCEEDED; i++)
            {
                DXGI_ADAPTER_DESC1 desc = default;
                selectedAdapter->GetDesc1(&desc);
                var packedLuid = ((ulong)(uint)desc.AdapterLuid.HighPart << 32) | desc.AdapterLuid.LowPart;
                var isSoftware = (desc.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) != 0;

                if (preferredAdapterLuid.HasValue)
                {
                    if (packedLuid == preferredAdapterLuid.Value && !isSoftware)
                    {
                        break;
                    }
                }
                else if (!isSoftware)
                {
                    break;
                }

                selectedAdapter->Release();
                selectedAdapter = null;
            }

            if (selectedAdapter == null)
            {
                ThrowIfFailed(factory->EnumAdapters1(0, &selectedAdapter));
            }

            var featureLevels = stackalloc uint[2] { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0 };
            uint actualFeatureLevel = 0;
            ThrowIfFailed(D3D11CreateDevice(
                selectedAdapter,
                D3D_DRIVER_TYPE_UNKNOWN,
                0,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                featureLevels,
                2,
                D3D11_SDK_VERSION,
                &baseDevice,
                &actualFeatureLevel,
                &baseContext));

            var iidDev5 = s_iidID3D11Device5;
            void* dev5 = null;
            ThrowIfFailed(QueryInterfaceCom(baseDevice, &iidDev5, &dev5));
            _device5 = dev5;

            var iidCtx4 = s_iidID3D11DeviceContext4;
            void* ctx4 = null;
            ThrowIfFailed(QueryInterfaceCom(baseContext, &iidCtx4, &ctx4));
            _context4 = ctx4;

            Logger.Info($"D3D11KeyedMutexBridge initialized (FeatureLevel=0x{actualFeatureLevel:X4}, PreferredLuid=0x{preferredAdapterLuid.GetValueOrDefault():X16}).");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            if (baseContext != null)
            {
                ReleaseCom(baseContext);
            }

            if (baseDevice != null)
            {
                ReleaseCom(baseDevice);
            }

            if (selectedAdapter != null)
            {
                selectedAdapter->Release();
            }

            if (factory != null)
            {
                factory->Release();
            }
        }
    }

    public void AttachSharedEngineFence(nint d3d12FenceNtHandle)
    {
        lock (_contextLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_sharedEngineFence != null)
            {
                ReleaseCom(_sharedEngineFence);
                _sharedEngineFence = null;
            }

            var iidFence = s_iidID3D11Fence;
            void* d3d11Fence = null;
            ThrowIfFailed(OpenSharedFence(_device5, d3d12FenceNtHandle, &iidFence, &d3d11Fence));
            _sharedEngineFence = d3d11Fence;
        }
    }

    public BridgeSlot CreateSlot(nint d3d12TextureNtHandle, uint width, uint height)
    {
        lock (_contextLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var slot = new BridgeSlot();
            IDXGIResource1* dxgiResource1 = null;

            try
            {
                var iidTex = s_iidID3D11Texture2D;
                void* srcTex = null;
                ThrowIfFailed(OpenSharedResource1(_device5, d3d12TextureNtHandle, &iidTex, &srcTex));
                slot.SrcTexture = srcTex;

                var texDesc = new D3D11_TEXTURE2D_DESC
                {
                    Width = width,
                    Height = height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                    SampleDescCount = 1,
                    SampleDescQuality = 0,
                    Usage = D3D11_USAGE_DEFAULT,
                    BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET,
                    CPUAccessFlags = 0,
                    MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX,
                };

                void* dstTex = null;
                ThrowIfFailed(CreateTexture2D(_device5, &texDesc, null, &dstTex));
                slot.DstTexture = dstTex;

                IDXGIKeyedMutex* keyedMutex = null;
                var iidKeyedMutex = typeof(IDXGIKeyedMutex).GUID;
                ThrowIfFailed(QueryInterfaceCom(dstTex, &iidKeyedMutex, (void**)&keyedMutex));
                slot.KeyedMutex = keyedMutex;

                var iidDxgiResource1 = typeof(IDXGIResource1).GUID;
                ThrowIfFailed(QueryInterfaceCom(dstTex, &iidDxgiResource1, (void**)&dxgiResource1));
                void* sharedHandle = null;
                ThrowIfFailed(dxgiResource1->CreateSharedHandle(null, DXGI_SHARED_RESOURCE_READ | (uint)DXGI_SHARED_RESOURCE_WRITE, null, &sharedHandle));
                slot.AvaloniaSharedNtHandle = (nint)sharedHandle;

                return slot;
            }
            catch
            {
                slot.Dispose();
                throw;
            }
            finally
            {
                if (dxgiResource1 != null)
                {
                    dxgiResource1->Release();
                }
            }
        }
    }

    public bool CopyFromD3D12ToSlot(BridgeSlot slot, ulong engineFenceValue)
    {
        lock (_contextLock)
        {
            if (_disposed || _context4 == null || _sharedEngineFence == null || slot.SrcTexture == null || slot.DstTexture == null || slot.KeyedMutex == null)
            {
                return false;
            }

            var waitHr = ContextWait(_context4, _sharedEngineFence, engineFenceValue);
            if (waitHr.FAILED)
            {
                Logger.Warning($"D3D11KeyedMutexBridge Context4::Wait failed (hr=0x{waitHr.value:X8}).");
                return false;
            }

            var acquireHr = slot.KeyedMutex->AcquireSync(0, 2000);
            if (acquireHr.FAILED || acquireHr.value == 0x00000102 /* WAIT_TIMEOUT */)
            {
                Logger.Warning($"D3D11KeyedMutexBridge AcquireSync(0) failed or timed out (hr=0x{acquireHr.value:X8}).");
                return false;
            }

            try
            {
                ContextCopyResource(_context4, slot.DstTexture, slot.SrcTexture);
            }
            finally
            {
                var releaseHr = slot.KeyedMutex->ReleaseSync(1);
                if (releaseHr.FAILED)
                {
                    Logger.Warning($"D3D11KeyedMutexBridge ReleaseSync(1) failed (hr=0x{releaseHr.value:X8}).");
                }
            }

            ContextFlush(_context4);
            return true;
        }
    }

    public void Dispose()
    {
        lock (_contextLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_sharedEngineFence != null)
            {
                ReleaseCom(_sharedEngineFence);
                _sharedEngineFence = null;
            }

            if (_context4 != null)
            {
                ReleaseCom(_context4);
                _context4 = null;
            }

            if (_device5 != null)
            {
                ReleaseCom(_device5);
                _device5 = null;
            }
        }
    }

    [DllImport("d3d11", ExactSpelling = true)]
    private static extern HRESULT D3D11CreateDevice(void* pAdapter, uint driverType, nint software, uint flags, uint* pFeatureLevels, uint featureLevels, uint sdkVersion, void** ppDevice, uint* pFeatureLevel, void** ppImmediateContext);

    private static HRESULT QueryInterfaceCom(void* obj, Guid* riid, void** ppv)
    {
        var vtbl = *(void***)obj;
        return ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, HRESULT>)vtbl[0])(obj, riid, ppv);
    }

    private static uint ReleaseCom(void* obj)
    {
        var vtbl = *(void***)obj;
        return ((delegate* unmanaged[Stdcall]<void*, uint>)vtbl[2])(obj);
    }

    private static HRESULT CreateTexture2D(void* device, D3D11_TEXTURE2D_DESC* pDesc, void* pInitialData, void** ppTexture2D)
    {
        var vtbl = *(void***)device;
        return ((delegate* unmanaged[Stdcall]<void*, D3D11_TEXTURE2D_DESC*, void*, void**, HRESULT>)vtbl[5])(device, pDesc, pInitialData, ppTexture2D);
    }

    private static HRESULT OpenSharedResource1(void* device1, nint hResource, Guid* returnedInterface, void** ppResource)
    {
        var vtbl = *(void***)device1;
        return ((delegate* unmanaged[Stdcall]<void*, nint, Guid*, void**, HRESULT>)vtbl[48])(device1, hResource, returnedInterface, ppResource);
    }

    private static HRESULT OpenSharedFence(void* device5, nint hFence, Guid* returnedInterface, void** ppFence)
    {
        var vtbl = *(void***)device5;
        return ((delegate* unmanaged[Stdcall]<void*, nint, Guid*, void**, HRESULT>)vtbl[67])(device5, hFence, returnedInterface, ppFence);
    }

    private static void ContextCopyResource(void* context, void* pDstResource, void* pSrcResource)
    {
        var vtbl = *(void***)context;
        ((delegate* unmanaged[Stdcall]<void*, void*, void*, void>)vtbl[47])(context, pDstResource, pSrcResource);
    }

    private static void ContextFlush(void* context)
    {
        var vtbl = *(void***)context;
        ((delegate* unmanaged[Stdcall]<void*, void>)vtbl[111])(context);
    }

    private static HRESULT ContextWait(void* context4, void* pFence, ulong value)
    {
        var vtbl = *(void***)context4;
        return ((delegate* unmanaged[Stdcall]<void*, void*, ulong, HRESULT>)vtbl[148])(context4, pFence, value);
    }
}
