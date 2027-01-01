using MultiTunnelDL.Core;

internal static class LocalEngine
{
    private sealed class GpuProgress : IProgress<string>
    {
        public void Report(string status)=>Console.Error.WriteLine(status);
    }
    // Concurrent MCP calls in this process must not interpret our own short-lived
    // profile lease as another desktop instance. Release before forwarding to an
    // independent owner so long-running desktop requests remain concurrent.
    private sealed class ProfileTurn : IDisposable
    {
        private static readonly SemaphoreSlim Turns=new(1,1);
        private int held;
        internal static async Task<ProfileTurn> Enter(CancellationToken token)
        {
            await Turns.WaitAsync(token);
            return new ProfileTurn{held=1};
        }
        public void Dispose(){if(Interlocked.Exchange(ref held,0)==1)Turns.Release();}
    }

    public static async Task<Reply> Run(string[] args, CancellationToken token)
    {
        if(args is ["app.update.status"])return new(true,AppUpdate.Status());
        if(args is ["app.update.check" or "app.update.install",..]){
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            UpdateResult result;
            if(args is ["app.update.check"])result=await AppUpdate.Run(token);
            else if(args is ["app.update.install",var version,var review,"--confirmed"])
                result=await AppUpdate.Run(token,version,review,true);
            else return new(false,null,"Target, test identifier and --confirmed required.","confirmation_required");
            return result.State is "available" or "current" or "handoff" ? new(true,result) :
                new(false,result,result.Message,result.State);
        }
        if (args is ["capabilities"]) return new(true,AppControl.Capabilities());
        if(args is ["theater-services"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,Engine.SavedTheaterServices());}
            catch(Exception e) when(e is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"The stored home cinema services could not be read.","theater_services");}
        }
        if(args is ["windows-share-review",var shareJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(shareJson.Length>65536)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<WindowsShareRequest>(shareJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedWindowsShareReview(request));
            }
            catch(Exception error) when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check files and text for Windows sharing.","windows_share_review");}
        }
        if(args is ["dlna-library-review",var libraryJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(libraryJson.Length>65536)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<DlnaLibraryRequest>(libraryJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedDlnaLibraryPreview(request));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Checking media and recipients.","dlna_library_review");}
        }
        if(args is ["daap-library-review",var daapLibraryJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(daapLibraryJson.Length>65536)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<DaapLibraryRequest>(daapLibraryJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedDaapLibraryPreview(request));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check audio files, private receivers and DAAP HTTP sharing.","daap_library_review");}
        }
        if(args is ["nearby-peers"] or ["nearby-peer-review",_])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="nearby-peers")return new(true,Engine.SavedNearbyPeers());
                if(args[1].Length>65536)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<LocalSendPeerChange>(args[1],Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedNearbyPeerChange(request));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check the device entry.","nearby_peer");}
        }
        if(args is ["quick-share-history"] or ["quick-share-review",_] or ["quick-share-receive-review",_])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="quick-share-history")return new(true,Engine.SavedQuickShareHistory());
                if(args[1].Length>65536)throw new FormatException();
                if(args[0]=="quick-share-review")
                {
                    var request=System.Text.Json.JsonSerializer.Deserialize<QuickShareRequest>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,Engine.SavedQuickShareReview(request));
                }
                var receive=System.Text.Json.JsonSerializer.Deserialize<QuickShareReceiveRequest>(args[1],Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedQuickReceiveReview(receive));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check Quick Share addresses and files.","quick_share_review");}
        }
        if(args is ["device-share-diagnostics"])
            return new(false,null,"For current device release diagnostics, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["device-link-adapters"] or ["airdrop-radio"] or ["airdrop-history"] or ["airdrop-review",_] or ["airdrop-receive-review",_] or
            ["airdrop-identity-status"] or ["airdrop-contacts"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="device-link-adapters")return new(true,Engine.DeviceLinkAdapters());
                if(args[0]=="airdrop-radio")return new(true,Engine.AirDropRadio());
                if(args[0]=="airdrop-history")return new(true,Engine.SavedAirDropHistory());
                if(args[0]=="airdrop-identity-status")return new(true,Engine.SavedAirDropIdentityStatus());
                if(args[0]=="airdrop-contacts")return new(true,Engine.SavedAirDropContacts());
                if(args[1].Length>65536)throw new FormatException();
                if(args[0]=="airdrop-review")
                    return new(true,Engine.SavedAirDropReview(System.Text.Json.JsonSerializer.Deserialize<AirDropSendRequest>(args[1],Storage.Json)??throw new FormatException()));
                return new(true,Engine.SavedAirDropReceive(System.Text.Json.JsonSerializer.Deserialize<AirDropReceiveRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check AirDrop adapter, counter and selection.","airdrop_review");}
        }
        if(args is ["miracast-readiness"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,await Task.Run(Engine.MiracastReadiness,token));}
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Miracast radio status is currently not available.","miracast_readiness");}
        }
        if(args is ["miracast-review",var miracastJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(miracastJson.Length>8192)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<MiracastReceiveRequest>(miracastJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedMiracastReview(request));
            }
            catch(Exception error) when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Miracast adapter and counterpart check.","miracast_review");}
        }
        if(args is ["airplay-receive-review",_] or ["airplay-receive-pairs"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="airplay-receive-pairs")return new(true,Engine.SavedAirPlayReceiverPairs());
                if(args[1].Length>8192)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<AirPlayReceiveRequest>(args[1],Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedAirPlayReceiveReview(request));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check AirPlay reception settings.","airplay_receive_review");}
        }
        if(args is ["cdp-review",_] or ["cdp-receive-review",_] or ["cdp-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="cdp-history")return new(true,Engine.SavedCdpHistory());
                if(args[1].Length>65536)throw new FormatException();
                if(args[0]=="cdp-review")
                    return new(true,Engine.SavedCdpReview(System.Text.Json.JsonSerializer.Deserialize<CdpSendRequest>(args[1],Storage.Json)??throw new FormatException()));
                return new(true,Engine.SavedCdpReceiveReview(System.Text.Json.JsonSerializer.Deserialize<CdpReceiveRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check near-by-sharing settings and files.","cdp_review");}
        }
        if(args is ["dlna-receive-review",var dlnaReceiveJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(dlnaReceiveJson.Length>8192)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<DlnaReceiveRequest>(dlnaReceiveJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedDlnaReceiveReview(request));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Test DLNA media receivers.","dlna_receive_review");}
        }
        if(args is ["obex-review",_] or ["obex-receive-review",_] or ["obex-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="obex-history")return new(true,Engine.SavedObexHistory());
                if(args[1].Length>65536)throw new FormatException();
                if(args[0]=="obex-review")
                    return new(true,Engine.SavedObexReview(System.Text.Json.JsonSerializer.Deserialize<ObexSendRequest>(args[1],Storage.Json)??throw new FormatException()));
                return new(true,Engine.SavedObexReceiveReview(System.Text.Json.JsonSerializer.Deserialize<ObexReceiveRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check Bluetooth file sharing.","obex_review");}
        }
        if(args is ["kde-review",_] or ["kde-peers"] or ["kde-history"] or ["kde-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="kde-peers")return new(true,Engine.SavedKdePeers());
                if(args[0]=="kde-history")return new(true,Engine.SavedKdeHistory());
                if(args[0]=="kde-status")return new(true,new KdeConnectStatus());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedKdeReview(System.Text.Json.JsonSerializer.Deserialize<KdeConnectRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check the KDE Connect connection.","kde_review");}
        }
        if(args is ["webdav-server-review",_] or ["webdav-file-review",_] or ["webdav-profiles"] or ["webdav-history"] or
            ["webdav-server-status"] or ["webdav-file-status"] or ["webdav-server-trees"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="webdav-profiles")return new(true,Engine.SavedWebDavProfiles());
                if(args[0]=="webdav-history")return new(true,Engine.SavedWebDavHistory());
                if(args[0]=="webdav-server-status")return new(true,new WebDavServerStatus());
                if(args[0]=="webdav-file-status")return new(true,new WebDavFileStatus());
                if(args[0]=="webdav-server-trees")return new(true,Array.Empty<WebDavStagedTree>());
                if(args[1].Length>65536)throw new FormatException();
                if(args[0]=="webdav-server-review")
                    return new(true,Engine.SavedWebDavServerReview(System.Text.Json.JsonSerializer.Deserialize<WebDavServerRequest>(args[1],Storage.Json)??throw new FormatException()));
                return new(true,Engine.SavedWebDavFileReview(System.Text.Json.JsonSerializer.Deserialize<WebDavFileRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check WebDAV settings.","webdav_review");}
        }
        if(args is ["smb-review",_] or ["smb-dfs-policy-review",_] or ["smb-channels-review",_] or ["smb-profiles"] or ["smb-history"] or ["smb-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="smb-profiles")return new(true,Engine.SavedSmbProfiles());
                if(args[0]=="smb-history")return new(true,Engine.SavedSmbHistory());
                if(args[0]=="smb-status")return new(true,new SmbFileStatus());
                if(args[1].Length>65536)throw new FormatException();
                if(args[0]=="smb-dfs-policy-review")
                    return new(true,Engine.SavedSmbDfsPolicy(System.Text.Json.JsonSerializer.Deserialize<SmbDfsPolicyRequest>(args[1],Storage.Json)??throw new FormatException()));
                if(args[0]=="smb-channels-review")
                    return new(true,Engine.SavedSmbChannels(System.Text.Json.JsonSerializer.Deserialize<SmbChannelPolicyRequest>(args[1],Storage.Json)??throw new FormatException()));
                return new(true,Engine.SavedSmbReview(System.Text.Json.JsonSerializer.Deserialize<SmbFileRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check SMB settings.","smb_review");}
        }
        if(args is ["ssh-file-review",_] or ["ssh-file-profiles"] or ["ssh-file-history"] or ["ssh-file-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="ssh-file-profiles")return new(true,Engine.SavedSshFileProfiles());
                if(args[0]=="ssh-file-history")return new(true,Engine.SavedSshFileHistory());
                if(args[0]=="ssh-file-status")return new(true,new SshFileStatus());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedSshFileReview(System.Text.Json.JsonSerializer.Deserialize<SshFileRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check SSH file settings.","ssh_file_review");}
        }
        if(args is ["ftp-share-review",_] or ["ftp-share-status"] or ["ftp-share-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="ftp-share-status")return new(true,new FtpShareStatus());
                if(args[0]=="ftp-share-history")return new(true,Engine.SavedFtpShareHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedFtpShareReview(System.Text.Json.JsonSerializer.Deserialize<FtpShareRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check FTP release settings.","ftp_share_review");}
        }
        if(args is ["private-ftp-profiles"] or ["private-ftp-review",_] or ["private-ftp-status"] or ["private-ftp-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="private-ftp-profiles")return new(true,Engine.SavedPrivateFtpProfiles());
                if(args[0]=="private-ftp-status")return new(true,new PrivateFtpStatus());
                if(args[0]=="private-ftp-history")return new(true,Engine.SavedPrivateFtpHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedPrivateFtpReview(System.Text.Json.JsonSerializer.Deserialize<PrivateFtpRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check private FTP settings.","private_ftp_review");}
        }
        if(args is ["smb-share-review",_] or ["smb-share-status"] or ["smb-share-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="smb-share-status")return new(true,new SmbShareStatus());
                if(args[0]=="smb-share-history")return new(true,Engine.SavedSmbShareHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedSmbShareReview(System.Text.Json.JsonSerializer.Deserialize<SmbShareRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check SMB release settings.","smb_share_review");}
        }
        if(args is ["nfs-share-review",_] or ["nfs-share-status"] or ["nfs-share-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="nfs-share-status")return new(true,new NfsShareStatus());
                if(args[0]=="nfs-share-history")return new(true,Engine.SavedNfsShareHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedNfsShareReview(System.Text.Json.JsonSerializer.Deserialize<NfsShareRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check NFS release settings.","nfs_share_review");}
        }
        if(args is ["ssh-share-review",_] or ["ssh-share-runtime"] or ["ssh-share-status"] or ["ssh-share-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="ssh-share-runtime")return new(true,Engine.SshShareRuntimeAvailable());
                if(args[0]=="ssh-share-status")return new(true,new SshShareStatus());
                if(args[0]=="ssh-share-history")return new(true,Engine.SavedSshShareHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedSshShareReview(System.Text.Json.JsonSerializer.Deserialize<SshShareRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check SSH release settings.","ssh_share_review");}
        }
        if(args is ["nfs-review",_] or ["nfs-profiles"] or ["nfs-history"] or ["nfs-status"] or ["nfs-tls-identity-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="nfs-profiles")return new(true,Engine.SavedNfsProfiles());
                if(args[0]=="nfs-history")return new(true,Engine.SavedNfsHistory());
                if(args[0]=="nfs-status")return new(true,new NfsFileStatus());
                if(args[0]=="nfs-tls-identity-status")return new(true,Engine.SavedNfsTlsIdentityStatus());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedNfsReview(System.Text.Json.JsonSerializer.Deserialize<NfsFileRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check NFS settings.","nfs_review");}
        }
        if(args is ["syncthing-review",_] or ["syncthing-device"] or ["syncthing-status"] or ["syncthing-status",_] or
            ["syncthing-files"] or ["syncthing-files",_] or ["syncthing-history"] or ["syncthing-folders"] or ["syncthing-sessions"] or
            ["syncthing-versions",_] or ["syncthing-versions",_,_])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="syncthing-device")return new(true,Engine.SavedSyncthingDevice());
                if(args[0]=="syncthing-status")return new(true,new SyncthingStatus());
                if(args[0]=="syncthing-files")return new(true,Array.Empty<SyncthingFile>());
                if(args[0]=="syncthing-sessions")return new(true,Array.Empty<SyncthingStatus>());
                if(args[0]=="syncthing-history")return new(true,Engine.SavedSyncthingHistory());
                if(args[0]=="syncthing-folders")return new(true,Engine.SavedSyncthingFolderViews());
                if(args[0]=="syncthing-versions")return new(true,Engine.SavedSyncthingVersions(args[1],args.Length==3?int.Parse(args[2]):0));
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedSyncthingReview(System.Text.Json.JsonSerializer.Deserialize<SyncthingRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check syncthing settings.","syncthing_review");}
        }
        if(args is ["webrtc-review",_] or ["webrtc-runtime"] or ["webrtc-status"] or ["webrtc-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="webrtc-runtime")return new(true,Engine.WebRtcRuntimeAvailable());
                if(args[0]=="webrtc-status")return new(true,new WebRtcStatus());
                if(args[0]=="webrtc-history")return new(true,Engine.SavedWebRtcHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedWebRtcReview(System.Text.Json.JsonSerializer.Deserialize<WebRtcRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check WebRTC settings.","webrtc_review");}
        }
        if(args is ["webrtc-media-review",_] or ["webrtc-media-status"] or ["webrtc-media-history"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="webrtc-media-status")return new(true,new WebRtcMediaStatus());
                if(args[0]=="webrtc-media-history")return new(true,Engine.SavedWebRtcMediaHistory());
                if(args[1].Length>65536)throw new FormatException();
                return new(true,Engine.SavedWebRtcMediaReview(System.Text.Json.JsonSerializer.Deserialize<WebRtcMediaRequest>(args[1],Storage.Json)??throw new FormatException()));
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check WebRTC media settings.","webrtc_media_review");}
        }
        if(args is ["webrtc-signal-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new WebRtcSignalStatus());
        if(args is ["private-media-profiles"] or ["private-media-download-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="private-media-profiles"?new(true,Engine.SavedPrivateMediaProfiles()):new(true,new PrivateMediaDownloadStatus());
        }
        if(args is ["slimproto-player-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new SlimProtoPlayerStatus());
        if(args is ["slimproto-player-start" or "slimproto-player-control",..])
            return new(false,null,"Open the desktop app for the LMS player.","instance_required");
        if(args is ["dlna-client-libraries"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,Engine.SavedDlnaLibraries());
        if(args is ["snapcast-listen-status"] or ["snapcast-broadcast-status"] or ["snapcast-capabilities"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0] switch
            {
                "snapcast-listen-status"=>new(true,new SnapcastListenStatus()),
                "snapcast-broadcast-status"=>new(true,new SnapcastBroadcastStatus()),
                _=>new(true,Engine.SavedSnapcastCapabilities())
            };
        }
        if(args is ["dacp-pair-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return new(true,new DacpPairStatus());
        }
        if(args is ["nearby-history"] or ["nearby-send-review",_] or ["nearby-receive-review",_])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="nearby-history")return new(true,Engine.SavedNearbyHistory());
                if(args[0]=="nearby-receive-review")
                {
                    var receive=System.Text.Json.JsonSerializer.Deserialize<LocalSendReceiveRequest>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,Engine.SavedNearbyReceive(receive));
                }
                var request=System.Text.Json.JsonSerializer.Deserialize<LocalSendRequest>(args[1],Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedNearbySend(request));
            }
            catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {return new(false,null,"Check files and LocalSend items.","nearby_review");}
        }
        if(args is ["tv-import-preview",var importPath,..])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args.Length>4 || args.Length>=3 && args[2] is not ("local" or "kodi"))throw new FormatException();
                bool kodi=args.Length>=3 && args[2]=="kodi";
                int offset=args.Length==4?int.Parse(args[3],System.Globalization.CultureInfo.InvariantCulture):0;
                if(offset<0)throw new FormatException();
                var review=await Task.Run(()=>TvLibrary.PreviewLocalImport(importPath,kodi,token),token);
                var sources=review.Sources.Skip(offset).Take(101).ToArray();
                return new(true,new{review.Summary,review.Revision,sources=sources.Take(100).ToArray(),
                    nextOffset=sources.Length==101?(int?)(offset+100):null});
            }
            catch(Exception error) when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check local source selection or page number.","tv_import");}
        }
        if(args is ["desktop-broadcast-review",var broadcastJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(broadcastJson.Length>8192)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<DesktopBroadcastRequest>(broadcastJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedDesktopBroadcastReview(request));
            }
            catch(Exception failure) when(failure is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check transmitter and protected connections.","broadcast_review");}
        }
        if(args is ["watch-titles",..] or ["watch-title-review",_])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(args[0]=="watch-title-review")
                {
                    if(args[1].Length>8192)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<WatchTitleChange>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,Engine.ReviewWatchTitle(request));
                }
                int offset=args.Length==1?0:args.Length==2?int.Parse(args[1],System.Globalization.CultureInfo.InvariantCulture):
                    throw new FormatException();
                if(offset<0)throw new FormatException();
                var rows=Engine.SavedWatchTitles().Skip(offset).Take(51).ToArray();
                return new(true,new{items=rows.Take(50).ToArray(),nextOffset=rows.Length==51?(int?)(offset+50):null});
            }
            catch(Exception error) when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check the title and watchlist.","watch_title");}
        }
        if(args is ["desktop-media-review",var requestJson])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                if(requestJson.Length>4096)throw new FormatException();
                var request=System.Text.Json.JsonSerializer.Deserialize<DesktopMediaRequest>(requestJson,Storage.Json)??throw new FormatException();
                return new(true,Engine.SavedDesktopMediaReview(request));
            }
            catch(Exception error) when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check stored medium or local action.","desktop_media");}
        }
        if(args is ["theater-metadata",_] or ["theater-artwork"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                return args[0]=="theater-artwork"?new(true,Engine.SavedTheaterArtwork()):
                    new(true,Engine.SavedTheaterMetadata(args[1]));
            }
            catch(Exception e) when(e is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check the stored media library entry.","theater_metadata");}
        }
        if(args is ["theater-reader-info" or "theater-reader-text" or "theater-reader-layout" or "theater-reader-ocr",..])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                int OffsetAt(int index)=>args.Length==index?0:
                    args.Length==index+1 && int.TryParse(args[index],out int offset) && offset>=0?offset:throw new FormatException();
                if(args is ["theater-reader-info",var book,..])return new(true,Engine.SavedReaderInfo(book,OffsetAt(2),token));
                if(args is ["theater-reader-text",var item,var page,..] && int.TryParse(page,out int pageNumber) && pageNumber>=0)
                    return new(true,Engine.SavedReaderText(item,pageNumber,OffsetAt(3),token));
                if(args is ["theater-reader-layout",var layoutBook,var layoutPage,..]&&int.TryParse(layoutPage,out int layoutIndex)&&layoutIndex>=0)
                    return new(true,Engine.SavedReaderLayout(layoutBook,layoutIndex,OffsetAt(3),token));
                if(args is ["theater-reader-ocr",var imageBook,var imagePage,..] && args.Length is 3 or 4 &&
                    int.TryParse(imagePage,out int imageIndex) && imageIndex>=0)
                    return new(true,Engine.SavedReaderOcr(imageBook,imageIndex,args.Length==4?args[3]:"",token));
                throw new FormatException();
            }
            catch(Exception e) when(e is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check document, number of pages or text position.","reader_query");}
        }
        if (args is ["playlist-preview",var playlist])
        {
            try { return new(true,Engine.PreviewPlaylist(playlist)); }
            catch(FormatException e) { return new(false,null,e.Message,"invalid_playlist"); }
        }
        if(args is ["windows-media-mode"] or ["media-playback-options"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,args[0]=="windows-media-mode"?(object)Engine.WindowsMediaPreferences():Engine.MediaPlaybackPreferences());}
            catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException)
            {return new(false,null,error.Message,"media_unavailable");}
        }
        if(args is ["media-audio-effects",var effectsContext])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,Engine.MediaAudioPreferences(effectsContext));}
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException)
            {return new(false,null,error.Message,"media_unavailable");}
        }
        if(args is ["media-bookmarks",var bookmarksId])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,Engine.SavedMediaBookmarks(bookmarksId));}
            catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException)
            {return new(false,null,error.Message,"media_unavailable");}
        }
        if(args is ["media-artwork-info",var artworkId])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,Engine.SavedMediaArtwork(artworkId,token));}
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check locally embedded cover.","media_artwork");}
        }
        if(args is ["document-metadata",var documentId])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{return new(true,Engine.SavedDocumentInfo(documentId,token));}
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check local book or comic metadata.","document_metadata");}
        }
        if(args is ["media-playlists"] or ["media-playlists",_])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                int offset=args.Length==1?0:int.Parse(args[1],System.Globalization.CultureInfo.InvariantCulture);
                if(offset<0)throw new FormatException();
                var rows=Engine.SavedMediaPlaylists().Skip(offset).Take(51).ToArray();
                return new(true,new{items=rows.Take(50).ToArray(),nextOffset=rows.Length==51?(int?)(offset+50):null});
            }
            catch(Exception e) when(e is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check playlists or number of pages.","invalid_playlist");}
        }
        if(args is ["tv-sources" or "tv-channels" or "tv-programme" or "tv-find" or "tv-rules" or "tv-rule-preview" or "tv-rule-review" or
            "tv-reminders" or "tv-reminder-review" or "tv-preferences" or
            "tv-recordings" or "tv-recording-titles" or "tv-record-preview" or "tv-record-partial-preview" or "tv-record-time-review" or "tv-record-continue-review" or "library-editions" or
            "tv-guide-mapping" or "tv-guide-candidates" or "tv-guide-review" or "tv-guide-fallbacks" or "tv-guide-fallback-review" or "tv-source-policy" or "tv-reception" or "tv-favorite" or "tv-capacity-review" or
            "tv-event-alternatives" or "tv-event-groups" or "tv-event-group-review" or "tv-hdhomerun-review",..])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try
            {
                static int Offset(string[] parameters,int offset)
                {
                    if(parameters.Length==offset)return 0;
                    if(parameters.Length==offset+1 && int.TryParse(parameters[offset],out int n) && n>=0)return n;
                    throw new FormatException();
                }
                static object Page<T>(IEnumerable<T> data,int start)
                {
                    var rows=data.Skip(start).Take(51).ToArray();
                    return new{items=rows.Take(50).ToArray(),nextOffset=rows.Length==51?(int?)(start+50):null};
                }
                if(args[0]=="tv-sources")
                    return new(true,Page(TvLibrary.Sources().OrderByDescending(x=>x.Enabled).Select(x=>new{
                        x.Id,x.Kind,x.Name,x.Publisher,x.Origin,x.Enabled,x.Count,x.Updated,x.EpgId,x.SuggestedGuideIds}),Offset(args,1)));
                if(args[0]=="tv-channels")
                {
                    var source=args.Length>1 && args[1]!="all"?args[1]:null;
                    var list=TvLibrary.Stations(source);
                    return new(true,Page(list.Select(x=>new{x.Id,x.SourceId,x.Name,x.Group,x.GroupIdentity,x.Favorite,x.Radio,x.Country,x.Language,x.LocalTuner,x.Now,x.Next,x.ReceptionPriority,x.AutomaticReception}),Offset(args,Math.Min(2,args.Length))));
                }
                if(args[0]=="tv-find")
                {
                    if(args.Length<2 || args[1].Length>4096)throw new FormatException();
                    var query=System.Text.Json.JsonSerializer.Deserialize<ProgrammeQuery>(args[1],Storage.Json)??throw new FormatException();
                    var stations=TvLibrary.Stations();
                    var schedules=TvLibrary.Schedule(stations,token);
                    return new(true,Page(TvLibrary.Find(stations,schedules,query,token,2001),Offset(args,2)));
                }
                if(args is ["tv-event-groups"])return new(true,TvLibrary.SavedEventGroups());
                if(args is ["tv-hdhomerun-review",var tunerRequest]&&tunerRequest.Length<=16384)
                {
                    var request=System.Text.Json.JsonSerializer.Deserialize<HdHomeRunLineupRequest>(tunerRequest,Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.PreviewHdHomeRun(request,token));
                }
                if(args is ["tv-event-alternatives",var referenceJson] && referenceJson.Length<=4096)
                {
                    var request=System.Text.Json.JsonSerializer.Deserialize<TvEventReference>(referenceJson,Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.EventAlternatives(request,token));
                }
                if(args is ["tv-event-group-review",var groupJson] && groupJson.Length<=16384)
                {
                    var request=System.Text.Json.JsonSerializer.Deserialize<TvEventGroupChange>(groupJson,Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.PreviewEventGroup(request));
                }
                if(args[0]=="tv-rules")
                    return new(true,Page(TvLibrary.RuleStates().Select(x=>new{x.Rule.Id,x.Rule.Match,x.Rule.Phrase,x.Rule.StationName,
                        x.Rule.Station,x.Rule.Source,x.Rule.Route,x.Rule.Before,x.Rule.After,x.Rule.SkipRepeat,x.Rule.Enabled,
                        x.Rule.Languages,x.Rule.Weekday,x.Rule.Season,x.Rule.Episode,x.Rule.Priority,x.Rule.SkipExisting,
                        x.Rule.MaximumMiB,x.Rule.RetentionDays,x.Rule.AudioMode,x.Rule.RequireSubtitles,x.Rule.SubtitleLanguage,
                        x.Rule.RequireAudioDescription,x.Rule.RequireHearingImpaired,x.Rule.TryAlternativeOnFailure,
                        x.Rule.ContinueAfterInterruption,x.Rule.Scope,x.Rule.SourceIds,x.Rule.AllowLocalTuners,x.Revision}),Offset(args,1)));
                if(args[0]=="tv-rule-review")
                {
                    if(args.Length!=2 || args[1].Length>8192)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<TvRuleChange>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.PreviewRuleChange(request));
                }
                if(args[0]=="tv-reminders")
                    return new(true,Page(TvLibrary.Reminders(),Offset(args,1)));
                if(args is ["tv-preferences"])return new(true,TvLibrary.ReadPreferences());
                if(args[0]=="tv-reminder-review")
                {
                    if(args.Length!=2 || args[1].Length>8192)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<TvReminderChange>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.PreviewReminder(request));
                }
                if(args[0]=="tv-guide-mapping" && args.Length==3)
                    return new(true,TvLibrary.GuideMapping(args[1],args[2]));
                if(args is ["tv-guide-fallbacks",var fallbackSource,var fallbackStation])
                    return new(true,TvLibrary.GuideFallbacks(fallbackSource,fallbackStation));
                if(args is ["tv-guide-fallback-review",var fallbackJson]&&fallbackJson.Length<=16384)
                {
                    var request=System.Text.Json.JsonSerializer.Deserialize<TvGuideFallbackChange>(fallbackJson,Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.PreviewGuideFallbacks(request));
                }
                if(args[0]=="tv-source-policy" && args.Length==2)
                    return new(true,TvLibrary.SourcePolicy(args[1]));
                if(args is ["tv-reception",var receptionSource,var receptionStation])
                    return new(true,TvLibrary.Reception(receptionSource,receptionStation));
                if(args[0]=="tv-capacity-review")
                {
                    if(args.Length!=2 || args[1].Length>8192)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<BroadcastCapacityChange>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.ReviewCapacity(request));
                }
                if(args[0]=="tv-favorite" && args.Length==3)
                    return new(true,TvLibrary.FavoriteStatus(args[1],args[2]));
                if(args[0]=="tv-guide-candidates" && args.Length is 3 or 4)
                    return new(true,TvLibrary.SavedGuideCandidates(args[1],args[2],args.Length==4?args[3]:null,token));
                if(args[0]=="tv-guide-review")
                {
                    if(args.Length!=2 || args[1].Length>8192)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<TvGuideMapChange>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,TvLibrary.PreviewGuideMap(request));
                }
                if(args[0]=="tv-recordings")
                    return new(true,Page(Engine.SavedBroadcastTasks(),Offset(args,1)));
                if(args[0]=="tv-recording-titles")
                {
                    if(args.Length<2)throw new FormatException();
                    return new(true,Page(Engine.SavedBroadcastTitles(args[1]),Offset(args,2)));
                }
                if(args[0]=="tv-record-preview")
                {
                    if(args.Length!=2 || args[1].Length>4096)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<BroadcastScheduleRequest>(args[1],Storage.Json)??
                        throw new FormatException();
                    return new(true,Engine.PreviewBroadcastSchedule(request));
                }
                if(args[0]=="tv-record-time-review")
                {
                    if(args.Length!=2 || args[1].Length>4096)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<BroadcastTimeChange>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,Engine.SavedRecordingTime(request));
                }
                if(args[0]=="tv-record-continue-review")
                {
                    if(args.Length!=2 || args[1].Length>4096)throw new FormatException();
                    var request=System.Text.Json.JsonSerializer.Deserialize<BroadcastContinuationRequest>(args[1],Storage.Json)??throw new FormatException();
                    return new(true,Engine.SavedBroadcastContinuation(request));
                }
                if(args[0]=="tv-record-partial-preview")
                {
                    if(args.Length!=2)throw new FormatException();
                    return new(true,Engine.SavedBroadcastPartial(args[1]));
                }
                if(args[0]=="library-editions")
                {
                    if(args.Length<2)throw new FormatException();
                    var group=Engine.SavedLibraryEditions(args[1]);
                    return new(true,new{group.SelectedId,group.Family,editions=Page(group.Editions,Offset(args,2))});
                }
                if(args[0]=="tv-rule-preview")
                {
                    if(args.Length<2)throw new FormatException();
                    var rule=TvLibrary.Rules().FirstOrDefault(r=>r.Id==args[1])??throw new FormatException();
                    return new(true,Page(Engine.SavedBroadcastRule(rule,token,500),Offset(args,2)));
                }
                if(args.Length<3)throw new FormatException();
                return new(true,Page(TvLibrary.Programme(args[1],args[2]),Offset(args,3)));
            }
            catch(Exception e) when(e is not OutOfMemoryException and not OperationCanceledException)
            {return new(false,null,"Check TV selection, profile or program guide.","invalid_tv_query");}
        }
        if(args is ["local-media",var operation,var file,var output,.. var extra]){
            if(extra.Length>1)return new(false,null,"Too many parameters.","media_arguments");
            try{
                var path=await LocalAiBridge.Media(operation,file,output,extra.FirstOrDefault(),token,new GpuProgress());
                return new(true,new{operation,path,local=true});
            }catch(GpuJobException e){return new(false,null,e.Message,e.Code);}
            catch(Exception e) when(e is not OperationCanceledException and not OutOfMemoryException){
                return new(false,null,e is FormatException or NotSupportedException?e.Message:"Check local files and integrity of the model package.","media_failed");
            }
        }
        if(args is ["model-list"] or ["model-summary" or "model-answer",_]){
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{
                // A first-run profile needs a directory before the privacy policy can be read.
                // Never replace an existing policy or create a missing password-protected profile.
                if(LocalUsers.Standard)
                {
                    if(OperatingSystem.IsLinux())
                        Directory.CreateDirectory(Storage.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    else Directory.CreateDirectory(Storage.Root);
                }
                if(args.Length==1)return new(true,await TextModels.Discover(token));
                return new(true,await TextModels.Apply(args[1],args[0]=="model-answer",token,new GpuProgress()));
            }catch(GpuJobException e){return new(false,null,e.Message,e.Code);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){
                return new(false,null,"Model call canceled.","model_cancelled");
            }catch(Exception ex) when(ex is not OperationCanceledException and not OutOfMemoryException){
                return new(false,null,"The chosen model is not ready. Check the selection of models.","model_unavailable");
            }
        }
        // Never route document contents to the desktop IPC layer or the web API.
        if(args is ["silica-status"] or ["silica-summary" or "local-auto-summary",_]){
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{
                if(args.Length==1){
                    var (model,access)=await WindowsSilica.DiagnosticsAsync(token);
                    return new(true,new{ready=model==0 && access=="Allowed",state=model,access,
                        readiness=WindowsSilica.Readiness(model),canPrepare=model==10 && access=="Allowed" && !AiPreferences.Load().OnlineDisabled,
                        alternative=WindowsSilica.AllowsLocalAlternative(model) && SignedPhi3.Installed?"phi3-mini-4k-int4":null,
                        detail=WindowsSilica.Describe(model)});
                }
                var state=await WindowsSilica.StatusAsync(token);
                var alternative=WindowsSilica.AllowsLocalAlternative(state) && SignedPhi3.Installed;
                if(args[0]=="local-auto-summary" && alternative){
                    var local=await LocalSummary.Create(new SignedPhi3(),args[1],token);
                    return new(true,new{model="phi3-mini-4k-int4",fallbackReason=WindowsSilica.Readiness(state),
                        local=true,verifiedContent=false,summary=local});
                }
                if(state!=0)return new(false,null,WindowsSilica.Describe(state),"windows_model_unavailable");
                var summary=await new WindowsSilica().Summarize(args[1],token);
                return new(true,new{model="windows-language-model",local=true,verifiedContent=false,summary});
            }catch(Exception e) when(e is FormatException or NotSupportedException){
                return new(false,null,e.Message,"windows_model_unavailable");
            }
        }
        if(args is ["ai-models"] or ["ai-summary",_]){
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            try{
                if(args.Length==1)return new(true,await SignedPhi3.Check(token));
                var summary=await LocalSummary.Create(new SignedPhi3(),args[1],token);
                return new(true,new{model="phi3-mini-4k-int4",local=true,verifiedContent=false,summary});
            }catch(Exception error) when(error is FormatException or NotSupportedException){
                return new(false,null,error.Message,"local_model_unavailable");
            }
        }
        if (args is ["app-references", .. var words])
            return new(true, AppReferenceCatalog.Find(string.Join(" ", words)));
        if (args is ["app-options", .. var optionWords])
            return new(true, LocalAppAudit.FindOption(string.Join(" ", optionWords)));
        if(args is ["local-users"])return new(true,LocalUsers.Status());
        if(args is ["local-security"])return new(true,LocalUsers.SecurityPolicy());
        if(args is ["file-reviews"])return new(true,Engine.SavedReviewSummary());
        if (args is ["nzb-feeds"]) return new(true, Engine.SavedNzbFeedStatuses());
        if (args is ["nzb-feeds","templates"]) return new(true,NzbFeedRules.Templates());
        if (args is ["app-presets", .. var presetWords])
            return new(true, AppSettingPreset.Find(string.Join(" ",presetWords)));
        if (args is ["source-lists", .. var ids])
        {
            var library = await LocalSourceLibrary.Open(token);
            if (ids.Length == 0)
                return new(true, library.Editions.Select(e => new { e.Id,e.App,e.Role,e.Version,e.Date,
                    e.ContentHash, Count = e.Values.Length, Limit = LocalSourceLibrary.Limit(e.Role) }).ToArray());
            var report = library.Compare(ids);
            return new(true,new { report.Lists,report.Total,report.Distinct,report.IdenticalLists,
                Usable = report.Entries.Count(e => e.Usable),Common = report.Entries.Count(e => e.Lists == report.Lists) });
        }
        if (args is ["app-audit", var reportPath])
        {
            using var report = await LocalAppAudit.Open(reportPath, token);
            return new(true, report.Counts);
        }
        if (args is ["local-source-preview", var sourceFile, .. var options] && options is [] or ["--addresses"])
        {
            var review = await Engine.ReviewLocalSourceFile(sourceFile, token);
            return new(true, new { review.Format, review.Sha256, review.Records, review.Rejected, review.Duplicates,
                review.Limited, Accepted = review.Addresses.Length, Addresses = options.Length == 1 ? review.Addresses : null });
        }
        if (args is ["qbit-plugin-preview", var package, .. var hash] && hash.Length <= 1)
            return new(true, await Engine.PreviewQbitPythonPackage(Path.GetFullPath(package), hash.SingleOrDefault(), token));
        if (args is ["btsearch-preview", var template, .. var digest] && digest.Length <= 1)
            return new(true, await Engine.PreviewBtSearch(Path.GetFullPath(template), digest.SingleOrDefault(), token));
        if (args is ["search-text-preview", var text]) return new(true, SearchText.Preview(text));
        if (args is ["usenet-preview", var nzbPath])
            return new(true, await Engine.PreviewLocalNzb(Path.GetFullPath(nzbPath), token));
        if (args is ["ares", "inspect", var arlnk]) return new(true, AresLink.Preview(arlnk));
        if (args is ["fasttrack", "inspect", var legacyLink]) return new(true, FastTrackLink.Preview(legacyLink));
        if (args is ["fasttrack", "inspect-export", var legacyExport]) return new(true, FastTrackLink.PreviewExport(legacyExport));
        if (args is ["fasttrack", "inspect-export-file", var legacyExportFile])
            return new(true, await FastTrackLink.PreviewExportFile(legacyExportFile, token));
        if (args is ["fasttrack", "inspect-dat", var legacyDat]) return new(true, await FastTrackDat.PreviewFile(legacyDat, token));
        if (args is ["fasttrack", "inspect-ip-filter", var ipFilterPath]) return new(true, await LegacyIpFilter.PreviewFile(ipFilterPath, token));
        if (args is ["fasttrack", "identify-file", var identifyPath]) return new(true, await FastTrackIdentity.ReadFile(identifyPath, token));
        if (args is ["biglybt-profile", "preview", var profile])
            return new(true, await Engine.PreviewBiglyBtProfile(profile, 0, 50, token));
        if (args is ["biglybt-profile", "preview", var profilePath, var profileOffset, var limit, .. var guard] &&
            (guard.Length == 0 || guard is ["--revision", _]))
        {
            try { return new(true, await Engine.PreviewBiglyBtProfile(profilePath, int.Parse(profileOffset), int.Parse(limit), token, guard.LastOrDefault())); }
            catch (BiglyBtProfileRevisionException error)
            { return new(false, new { error.CurrentRevision }, error.Message, "biglybt_profile_revision_changed"); }
        }
        if (args is ["biglybt-chat", "inspect", var chatLink, .. var chatPort] && chatPort.Length <= 1)
        {
            int port = BiglyBtChat.DefaultPort;
            if (chatPort is [var value] && !int.TryParse(value, out port))
                throw new FormatException(I18n.Diagnostic("Choose a local BiglyBT port between 1024 and 65535.", "f2c0a47a29d3"));
            return new(true, BiglyBtChat.Preview(chatLink, port));
        }
        if (args is ["biglybt-chat", "link", var mode, var channel]) return new(true, BiglyBtChat.Create(mode, channel));
        using var turn=await ProfileTurn.Enter(token);
        using var ownership = Storage.TryOwn();
        if (ownership is null)
        {
            turn.Dispose();
            return await Commands.Send(args, token);
        }
        if (args is [var queueCommand, var queueInput] && queueCommand is "queue-preview" or "queue-links")
            return await Commands.QueueSavedLinks(queueInput, queueCommand == "queue-preview", token);
        if (args is ["torrent-trackers", var trackerTask, "review"])
            return await Commands.ReviewSavedTorrentTrackers(trackerTask, null, apply: false);
        if (args is ["torrent-trackers", var trackerJob, var trackerCommand, var trackerInput] && trackerCommand is "review" or "apply-review")
            return await Commands.ReviewSavedTorrentTrackers(trackerJob, trackerInput, trackerCommand == "apply-review");
        if (await Commands.ReadSavedQuery(args, token) is { } saved) return saved;
        if(args is ["tv-record-schedule" or "tv-record-stop" or "tv-record-partial-save" or "tv-record-time-save" or "tv-record-continue" or "tv-rule-save" or "tv-rule-state" or "tv-guide-save" or "tv-favorite-save" or
            "tv-reminder-save" or "tv-reminder-remove" or "tv-preferences-save" or "tv-event-group-save" or "tv-event-group-remove",..])
            return new(false,null,"For recording scheduling or stopping, MultiTunnelDL or the CLI service must be open.","instance_required");
        if(args is ["media-playlist-save" or "media-playlist-remove" or "media-chapters" or "media-bookmark-save" or "windows-media-mode-save" or "media-playback-options-save" or "media-audio-effects-save" or "theater-metadata-save" or "theater-artwork-save" or
            "desktop-media-open" or "desktop-broadcast-open" or "watch-title-save" or "watch-title-remove",..])
            return new(false,null,"To change a playlist, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["theater-relays"])return new(true,Array.Empty<TheaterRelayView>());
        if(args is ["airplay-groups"])return new(true,Array.Empty<AirPlayGroupView>());
        if(args is ["dlna-library-status"] or ["dlna-library-catalog"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="dlna-library-status"?new(true,new DlnaLibraryStatus()):new(true,new DlnaLibraryCatalog(null,0,[]));
        }
        if(args is ["daap-library-status"] or ["daap-library-catalog"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="daap-library-status"?new(true,new DaapLibraryStatus()):new(true,new DaapLibraryCatalog(null,0,[],[]));
        }
        if(args is ["mpd-library-queue"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return new(true,new MpdLibraryQueue(null,0,new(),[]));
        }
        if(args is ["slim-library-queue"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return new(true,new SlimLibraryQueue(null,0,new(),[]));
        }
        if(args is ["theater-preparations"])return new(true,Array.Empty<TheaterPreparationView>());
        if(args is ["nearby-status"] or ["nearby-receive-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="nearby-status"?new(true,new LocalSendStatus()):new(true,new LocalSendReceiveStatus());
        }
        if(args is ["quick-share-status"] or ["quick-share-receive-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="quick-share-status"?new(true,new QuickShareStatus()):new(true,new QuickShareReceiveStatus());
        }
        if(args is ["airdrop-status"] or ["airdrop-receive-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="airdrop-status"?new(true,new AirDropSendStatus()):new(true,new AirDropReceiveStatus());
        }
        if(args is ["miracast-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new MiracastReceiveStatus());
        if(args is ["miracast-open" or "miracast-stop" or "miracast-input",..])
            return new(false,null,"For Miracast open the desktop app.","instance_required");
        if(args is ["carlink-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new CarlinkStatus());
        if(args is ["carlink-devices" or "carlink-microphones" or "carlink-review" or "carlink-open" or "carlink-input" or "carlink-stop",..])
            return new(false,null,"Open the desktop app for USB projection.","instance_required");
        if(args is ["android-auto-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new AndroidAutoStatus());
        if(args is ["android-auto-review" or "android-auto-open" or "android-auto-input" or "android-auto-stop" or "android-auto-microphones" or "android-auto-usb-devices" or "android-auto-artwork",..])
            return new(false,null,"For Android Auto open the desktop app.","instance_required");
        if(args is ["airplay-receive-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new AirPlayReceiveStatus());
        if(args is ["airplay-mirror-send-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new AirPlayMirrorSendStatus());
        if(args is ["airplay-mirror-send-review" or "airplay-mirror-send-start" or "airplay-mirror-send-stop",..])
            return new(false,null,"For AirPlay screen sharing, open the desktop app.","instance_required");
        if(args is ["airplay-relay-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new AirPlayRelayStatus());
        if(args is ["airplay-relay-review" or "airplay-relay-start" or "airplay-relay-stop",..])
            return new(false,null,"Open an ongoing AirPlay reception for audio sharing.","instance_required");
        if(args is ["airplay-receive-open" or "airplay-receive-approve" or "airplay-receive-stop" or "airplay-receive-forget",..])
            return new(false,null,"For AirPlay reception and pairing management, open the desktop app.","instance_required");
        if(args is ["cdp-status"] or ["cdp-receive-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="cdp-status"?new(true,new CdpSendStatus()):new(true,new CdpReceiveStatus());
        }
        if(args is ["cdp-discover" or "cdp-start" or "cdp-verify" or "cdp-stop" or "cdp-receive-start" or "cdp-receive-approve" or "cdp-receive-stop",..])
            return new(false,null,"For the confirmed near-sharing transmission, open MultiTunnelDL or CLI service.","instance_required");
        if(args is ["dlna-receive-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new DlnaReceiveStatus());
        if(args is ["dlna-receive-open" or "dlna-receive-approve" or "dlna-receive-control" or "dlna-receive-stop",..])
            return new(false,null,"Open the desktop app for the DLNA media receiver.","instance_required");
        if(args is ["obex-ftp-profiles"] or ["obex-ftp-history"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):
                new(true,args[0]=="obex-ftp-profiles"?(object)Engine.SavedObexFtpProfiles():Engine.SavedObexFtpHistory());
        if(args is ["obex-ftp-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new ObexFtpStatus());
        if(args is ["obex-ftp-share-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new ObexFtpShareStatus());
        if(args is ["obex-ftp-share-review",var obexFtpShareReview])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):
                new(true,Engine.SavedObexFtpShareReview(System.Text.Json.JsonSerializer.Deserialize<ObexFtpShareRequest>(obexFtpShareReview,Storage.Json)??throw new FormatException()));
        if(args is ["obex-ftp-share-start" or "obex-ftp-share-approve" or "obex-ftp-share-stop",..])
            return new(false,null,"For Bluetooth folder sharing, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["obex-ftp-profile-save" or "obex-ftp-profile-forget" or "obex-ftp-browse" or "obex-ftp-action" or "obex-ftp-stop" or
            "obex-ftp-tree-review" or "obex-ftp-tree-start",..])
            return new(false,null,"For Bluetooth file servers open the desktop app.","instance_required");
        if(args is ["obex-status"] or ["obex-receive-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="obex-status"?new(true,new ObexSendStatus()):new(true,new ObexReceiveStatus());
        }
        if(args is ["obex-start" or "obex-stop" or "obex-receive-start" or "obex-receive-approve" or "obex-receive-stop",..])
            return new(false,null,"For Bluetooth file sharing, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["xiaomi-qr-send-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new XiaomiQrSendStatus());
        if(args is ["xiaomi-qr-send-review" or "xiaomi-qr-send-start" or "xiaomi-qr-send-stop",..])
            return new(false,null,"For ShareMe sends, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["quick-share-direct-owner-adapters"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,Engine.QuickShareDirectOwnerAdapters());
        if(args is ["quick-share-direct-adapters"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,Engine.QuickShareDirectAdapters());
        if(args is ["mta-group-adapters"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,Engine.MtaGroupAdapters());
        if(args is ["mta-group-review" or "mta-group-start",..])
            return new(false,null,"For MTA group reception, open MultiTunnelDL or CLI service.","instance_required");
        if(args is ["kde-start" or "kde-stop" or "kde-pair" or "kde-pair-confirm" or "kde-unpair" or "kde-share-review" or "kde-share" or
            "kde-approve" or "kde-ping" or "kde-forget" or "kde-clipboard-review" or "kde-clipboard-send" or "kde-media" or "kde-find" or
            "kde-notifications" or "kde-notification-control" or "kde-notification-send" or "kde-remote-input" or
            "kde-commands" or "kde-commands-refresh" or "kde-command-review" or "kde-command-run" or
            "kde-volume" or "kde-volume-refresh" or "kde-volume-review" or "kde-volume-set" or
            "kde-calls" or "kde-call-mute-review" or "kde-call-mute" or "kde-connectivity-request" or
            "kde-presenter" or "kde-sftp-share-review" or "kde-sftp-share-start" or "kde-sftp-share-close" or
            "kde-sftp-request" or "kde-sftp-list" or "kde-sftp-review" or "kde-sftp-download" or "kde-sftp-close",..])
            return new(false,null,"Open for KDE Connect MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["webdav-server-start" or "webdav-server-access" or "webdav-server-approve" or "webdav-server-publish" or "webdav-server-publish-tree" or "webdav-server-stop" or
            "webdav-probe" or "webdav-profile-save" or "webdav-profile-forget" or "webdav-list" or "webdav-file-start" or "webdav-file-stop" or
            "webdav-edit-review" or "webdav-edit" or "webdav-remote-locks" or "webdav-tree-review" or "webdav-tree-start",..])
            return new(false,null,"Open for WebDAV MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["smb-probe" or "smb-profile-save" or "smb-profile-forget" or "smb-list" or "smb-dfs" or "smb-dfs-policy-save" or
            "smb-channels-save" or "smb-start" or "smb-stop" or "smb-tree-review" or "smb-tree-start",..])
            return new(false,null,"Open for SMB MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["ssh-file-probe" or "ssh-file-profile-save" or "ssh-file-profile-forget" or "ssh-file-list" or "ssh-file-start" or "ssh-file-stop" or
            "ssh-tree-review" or "ssh-tree-start",..])
            return new(false,null,"Open for SFTP and SCP MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["ftp-share-start" or "ftp-share-access" or "ftp-share-approve" or "ftp-share-stop",..])
            return new(false,null,"For FTP sharing, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["private-ftp-probe" or "private-ftp-profile-save" or "private-ftp-profile-forget" or "private-ftp-list" or "private-ftp-start" or
            "private-ftp-stop" or "private-ftp-tree-review" or "private-ftp-tree-start",..])
            return new(false,null,"For private FTP connections, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["smb-share-start" or "smb-share-access" or "smb-share-approve" or "smb-share-stop",..])
            return new(false,null,"For SMB sharing, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["ssh-share-start" or "ssh-share-access" or "ssh-share-approve" or "ssh-share-publish" or "ssh-share-stop",..])
            return new(false,null,"For SSH sharing, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["nfs-share-start" or "nfs-share-approve" or "nfs-share-publish" or "nfs-share-stop",..])
            return new(false,null,"Open MultiTunnelDL or CLI service for NFS sharing.","instance_required");
        if(args is ["nfs-probe" or "nfs-profile-save" or "nfs-profile-forget" or "nfs-list" or "nfs-start" or "nfs-stop" or "nfs-tls-identity" or
            "nfs-tree-review" or "nfs-tree-start",..])
            return new(false,null,"Open for NFS MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["syncthing-identity" or "syncthing-start" or "syncthing-receive-review" or "syncthing-receive" or "syncthing-stop" or "syncthing-partial-review" or "syncthing-partial-clear" or
            "syncthing-version-restore-review" or "syncthing-version-remove-review" or "syncthing-version-restore" or "syncthing-version-remove" or
            "syncthing-folder-action-review" or "syncthing-folder-action",..])
            return new(false,null,"Open for Syncthing MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["webrtc-start" or "webrtc-description" or "webrtc-remote" or "webrtc-send-review" or "webrtc-send" or "webrtc-approve" or "webrtc-stop",..])
            return new(false,null,"Open for WebRTC MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["webrtc-media-capture-devices" or "webrtc-media-start" or "webrtc-media-description" or "webrtc-media-remote" or "webrtc-media-watch" or "webrtc-media-stop",..])
            return new(false,null,"For WebRTC media open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["webrtc-signal-start" or "webrtc-signal-access" or "webrtc-signal-connect" or "webrtc-signal-discover" or "webrtc-signal-stop",..])
            return new(false,null,"For WebRTC signaling, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["private-media-profile-save" or "private-media-profile-forget" or "private-media-discover" or "private-file-discover" or "device-services-discover" or "private-media-browse" or "private-media-control" or
            "private-media-download" or "private-media-download-stop" or "private-media-play" or "private-media-artwork-export" or
            "soundbridge-offer-review" or "soundbridge-offer-start" or "soundbridge-offer-stop" or "soundbridge-offer-status",..])
            return new(false,null,"For local media devices open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["snapcast-listen" or "snapcast-listen-stop" or "snapcast-broadcast-review" or "snapcast-broadcast-start" or
            "snapcast-broadcast-update" or "snapcast-broadcast-stop",..])
            return new(false,null,"For Snapcast output, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["dacp-pair-start" or "dacp-pair-pin" or "dacp-pair-stop",..])
            return new(false,null,"For DACP coupling open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["windows-cast-status"] or ["wifi-direct-status"])
        {
            if(LocalUsers.Locked)return new(false,null,"Profile locked.","locked");
            return args[0]=="windows-cast-status"?new(true,new WindowsCastStatus()):new(true,new WindowsDirectStatus());
        }
        if(args is ["windows-device-discover" or "windows-cast-review" or "windows-cast-open" or "windows-cast-control" or
            "wifi-direct-review" or "wifi-direct-open" or "wifi-direct-connect" or "wifi-direct-control",..])
            return new(false,null,"Open MultiTunnelDL for the selected Windows device connection.","instance_required");
        if(args is ["bluetooth-wake-status"])return new(true,null);
        if(args is ["bluetooth-capabilities" or "bluetooth-discover" or "bluetooth-wake",..])
            return new(false,null,"For Bluetooth device actions, open MultiTunnelDL or the CLI service.","instance_required");
        if(args is ["windows-share-open",..])
            return new(false,null,"Open the desktop app to share.","instance_required");
        if(args is ["service-change-review" or "service-change" or "service-removal-review" or "service-removal" or
            "airplay-sap-review" or "airplay-sap-configure" or "airplay-pairing-review" or "airplay-pairing-begin" or "airplay-pairing-finish" or "airplay-pairing-cancel" or "airplay-pairing-forget",..])
            return new(false,null,"Open MultiTunnelDL or CLI service for confirmed service management.","instance_required");
        if(args is ["podcasts"])return new(true,Engine.SavedPodcastSubscriptions());
        if(args is ["podcast-episodes",var savedPodcast])return new(true,Engine.SavedPodcastEpisodes(savedPodcast));
        if(args is ["subsonic-download-status"])
            return LocalUsers.Locked?new(false,null,"Profile locked.","locked"):new(true,new PrivateMediaDownloadStatus());
        if(args is ["airplay-remote-review" or "airplay-remote-command" or "airplay-group-review" or "airplay-group-start" or "airplay-group-command" or "theater-browse" or "theater-catalog" or "theater-catalog-action-review" or "theater-catalog-action" or "theater-preview" or "theater-send" or "theater-media-inspect" or "library-file-properties" or
            "podcast-review" or "podcast-save" or "podcast-refresh" or "podcast-remove" or "podcast-import-review" or "podcast-import" or
            "podcast-download-review" or "podcast-download" or "theater-preparation-cancel" or "theater-relay-revoke" or "theater-server-play-review" or "theater-server-play" or "cast-certificate-review" or "theater-device-review" or
            "owntone-browse" or "owntone-control" or "subsonic-browse" or "subsonic-control" or "subsonic-artwork" or "subsonic-lyrics" or "subsonic-download" or "subsonic-download-stop" or
            "dlna-library-start" or "dlna-library-stop" or "dlna-library-change-review" or "dlna-library-change" or
            "daap-library-start" or "daap-library-stop" or "daap-library-change-review" or "daap-library-change" or "daap-library-credentials" or
            "daap-library-playlist-review" or "daap-library-playlist-apply" or
            "mpd-library-action-review" or "mpd-library-action" or "slim-library-action" or
            "dlna-client-review" or "dlna-client-select" or "dlna-client-browse" or "dlna-client-version" or "dlna-client-download" or "dlna-client-status" or "dlna-client-stop" or "dlna-client-artwork" or
            "ipa-inspect" or "ipa-download" or "ipa-export" or "apple-usb-list" or "apple-usb-info" or "apple-usb-apps" or
            "apple-usb-archives" or "apple-usb-app-action-review" or "apple-usb-app-action" or
            "apple-usb-files" or "apple-usb-download" or "apple-usb-install" or "apple-usb-status" or "apple-usb-stop" or
            "apple-usb-upload-review" or "apple-usb-upload" or "apple-usb-edit-review" or "apple-usb-edit" or "apple-usb-tree-review" or "apple-usb-tree" or "apple-usb-history" or
            "apple-mirror-tools" or "apple-mirror-start" or "apple-mirror-status" or "apple-mirror-stop" or
            "quick-share-discover" or "quick-share-start" or "quick-share-code" or "quick-share-stop" or
            "quick-share-receive-start" or "quick-share-receive-approve" or "quick-share-receive-stop" or
            "airdrop-discover" or "airdrop-peer" or "airdrop-start" or "airdrop-stop" or "airdrop-receive-start" or "airdrop-receive-approve" or "airdrop-receive-stop" or
            "airdrop-setup" or "airdrop-setup-download" or "airdrop-setup-verify" or "airdrop-wait-adapter" or
            "airdrop-native-cards" or "airdrop-native-review" or "airdrop-native-start" or "airdrop-native-status" or "airdrop-native-stop" or
            "miracast-send-review" or "miracast-send-start" or "miracast-send-status" or "miracast-send-stop" or
            "airdrop-identity-import" or "airdrop-identity-forget" or "airdrop-contact-save" or "airdrop-contact-forget" or
            "nearby-peer" or "nearby-discover" or "nearby-peer-save" or "nearby-peer-remove" or "nearby-send" or "nearby-stop" or "nearby-receive-start" or "nearby-receive-approve" or "nearby-receive-stop" or
            "automation-browse" or "automation-search-review" or "automation-search" or "prowlarr-import-review" or "prowlarr-import" or
            "tv-source-policy-save" or "tv-source-refresh-review" or "tv-source-refresh" or "tv-import-save" or "tv-capacity-save" or "tv-reception-save" or "tv-hdhomerun-import" or "tv-guide-fallback-save" or
            "tv-repository-browse" or "tv-repository-preview" or "tv-repository-import",..])
            return new(false,null,"For device actions, open MultiTunnelDL or the CLI service.","instance_required");
        if (args is ["biglybt-chat", "open", .. var chatArguments])
            return await Commands.OpenBiglyBtChatLocally(chatArguments, token);
        if (Commands.ChangeSavedLibrary(args) is { } libraryChanged) return libraryChanged;
        if (Commands.ChangeSavedSearchPreset(args) is { } searchChanged) return searchChanged;
        if (args is ["search-presets", ..])
            return new(false, null, "To start the search, open MultiTunnelDL or multitunneldl-cli serve.", "instance_required");
        if (args is ["library-views", ..])
            return new(false, null, "Unknown Library View Command: Use library views, run, save or remove.", "invalid_arguments");
        if(args is ["content-grants",..])
            return new(false,null,"Manage shares in the running desktop app.","instance_required");
        if (args is ["builtin-plugins"]) return new(true, Engine.BuiltinPlugins());
        if (args is ["integrations" or "content-export" or "content-index" or "content-slots" or "content-metadata" or "content-package" or "builtin-preview" or "builtin-routes" or "builtin-queue-json", ..])
            return new(false, null, "To check and single-row open MultiTunnelDL or multitunneldl-cli serve.", "instance_required");
        if (args is ["extension-preview", _, _, "--hold"] or ["extension-preview", _, _, _, "--hold"])
            return new(false, null, "For a cached preview, the desktop or CLI service must be open.", "instance_required");
        if (args is ["search-runs"]) return new(true, Array.Empty<SearchRunStatus>());
        if (args is ["search-runs", ..])
            return new(false, null, "For ongoing searches, the desktop or multitunneldl-cli serve must be open.", "instance_required");
        if (args is ["fasttrack", "config"]) return new(true, Engine.GetSavedFastTrackSettings());
        if (args is ["fasttrack", "status"]) return new(true, Engine.GetSavedFastTrackStatus());
        if (args is ["i2p-torrent", "status"]) return new(true, Engine.GetSavedI2pTorrentStatus());
        if (args is ["i2p-torrent", "seed-local", _, _, _, _] ||
            args is ["i2p-torrent", "seed-job", _, var duration, _, ..] && int.TryParse(duration, out int durationMinutes) && durationMinutes > 0)
            return new(false, null, "For I2P seeding, the desktop or multitunneldl-cli serve must be open.", "instance_required");
        if (args is ["tor-share", "status" or "stop"]) return new(true, new TorShareStatus("idle"));
        if (args is ["tor-share", "start", _])
            return new(false, null, "For file sharing, a MultiTunnelDL instance must run with managed Tor.", "instance_required");
        if (args is ["limewire-transfer"]) return new(true, null);
        if (args is ["extension-inventory"]) return new(true, Engine.GetSavedExtensionInventory());
        if (args is ["extension-history"]) return new(true, Engine.GetSavedExtensionHistory());
        if (args is ["archive-automation"]) return new(true, Engine.GetSavedArchiveAutomation());
        if (args is ["archive-preview", var archiveInput])
            return new(true, await Engine.PreviewSavedArchive(archiveInput, token));
        if (args is ["archive-extract", var extractionInput])
            return await Commands.ExtractSavedArchive(extractionInput, token);
        if (args is ["archive-task", var task]) return new(true, Engine.GetSavedArchiveWorkStatus(task));
        if (args is ["archive-task", _, "stop" or "retry", ..])
            return new(false, null, "For archive actions, the desktop or CLI service must be open.", "instance_required");
        if (args is ["ares", "config"]) return new(true, Engine.GetSavedAresSettings());
        if (args is ["winmx" or "ares", "chat", "status"] ||
            args is ["winmx" or "ares", "chat", "status", var after] && long.TryParse(after, out long number) && number >= 0)
            return new(true, LegacyRoomSnapshot.Idle);
        if (args is ["winmx" or "ares", "chat", "join" or "send" or "delivery" or "leave", ..])
            return new(false, null, "For chat, the desktop or CLI service must be open.", "instance_required");
        if (args is ["winmx", "wpn", "status"]) return new(true, Engine.GetSavedWinMxWpnStatus());
        if (args is ["ares", "dht", "list"]) return new(true, Engine.SavedDiscoverySummary(Engine.AresDhtRole));
        if (args is ["winmx", "wpn", "caches"]) return new(true, Engine.SavedDiscoverySummary(Engine.WinMxCacheRole));
        if (args is ["winmx", "wpn", "stop", _])
            return new(false, null, "For this WPN operation, an app instance must run.", "instance_required");
        if (args is ["winmx", "wpn", "config"]) return new(true, Engine.GetSavedWinMxWpnSettings());
        if (args is ["opennap", "status" or "upload-options"]) return new(true, null);
        if (args is ["opennap", "upload-options", _, _])
            return new(false, null, "For the upload limits, the OpenNap server must run.", "instance_required");
        if (args is ["opennap", "wsx", "list"]) return new(true, Engine.GetSavedOpenNapServers());
        if (args is ["opennap", "wsx", "export", var wsxExport]) return await Commands.ExportSavedWsx(wsxExport, token);
        if (args is ["opennap", "wsx", "preview", var wsx])
            return new(true, await Engine.PreviewSavedWinMxWsx(wsx, false, token));
        if (args is ["opennap", "wsx", "preview", var numericWsx, "--include-ip"])
            return new(true, await Engine.PreviewSavedWinMxWsx(numericWsx, true, token));
        if (args is ["gnutella", "status"]) return new(true, Engine.GetSavedGnutellaStatus());
        if (args is ["gnutella", "config"]) return new(true, Engine.GetSavedGnutellaSettings());
        if (args is ["gnutella", "oob", "config"]) return new(true, Engine.GetSavedGnutellaSettings().Oob ?? new(false));
        if (args is ["gnutella", "mojito", "config"])
            return new(true, Engine.GetSavedGnutellaSettings().Mojito ?? new(false, []));
        if (args is ["gnutella-shares", "list"]) return new(true, Engine.GetSavedGnutellaShares());
        if (args is ["gnutella-shares", "status" or "stop"])
            return new(true, new GnutellaSharingStatus("idle", "Gnutella releases are off."));
        if (args is ["gnutella-shares", "start", ..])
            return new(false, null, "For ongoing Gnutella shares, the desktop program or CLI service must be open.",
                "instance_required");
        if (args is ["ed2k-shares", "start", _] or ["ed2k-shares", "start", _, "server"] or
            ["ed2k-shares", "start", _, "kad", _, _] or ["ed2k-shares", "cancel", _])
            return new(false, null, "Start the desktop or multitunneldl-cli serve so that the eD2k reception continues.",
                "instance_required");
        await using var engine = new Engine(false);
        using var listenerStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listener = Task.Run(() => Commands.Listen(engine, listenerStop.Token));
        try { return await Commands.Execute(engine, args, token); }
        finally
        {
            await listenerStop.CancelAsync();
            await listener;
        }
    }
}
