; Dinlet kurulum betiği (Inno Setup 6). Derleme: kurulum\paketle.ps1 önce programı yayımlar, sonra bu betiği derler.

#ifndef Surum
  #error Surum verilmedi; paketle.ps1 kullanın
#endif
#define Exe "Dinlet.exe"
#define Slogan "Dinlet'te dinleyin, dinlerken dinlenin."
; Deneme kurulumu ayrı bir program gibi davranır; gerçek Dinlet kurulumuna dokunmaz.
#ifdef Deneme
  #define Ad "Dinlet Deneme"
  #define Kimlik "3F0C8F0E-52C7-4C55-8C5B-0E6E9A0D7B11"
#else
  #define Ad "Dinlet"
  #define Kimlik "B7C5A0D4-6E0F-4B1B-9D6B-2F8E5C61A9D3"
#endif

[Setup]
; Sabit kimlik: yeni sürüm eskisinin üstüne kurulur, Windows'un uygulama listesinde tek satır görünür.
AppId={{{#Kimlik}}
AppName={#Ad}
AppVersion={#Surum}
AppVerName={#Ad} {#Surum}
AppPublisher=Salih Eroğul
AppCopyright=© 2026 Salih Eroğul
VersionInfoVersion={#DosyaSurumu}
VersionInfoProductName={#Ad}
VersionInfoDescription={#Ad} kurulumu
; Kimler için kurulacağı aşağıdaki seçim düğmeli sayfada sorulur. "Tüm kullanıcılar" seçilirse kurulum yönetici izniyle
; yeniden başlar; Inno'nun hazır kutusu ekran okuyucuyla bu kadar rahat okunmuyor.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
DefaultDirName={autopf}\{#Ad}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=Cikti
OutputBaseFilename=Dinlet-{#Surum}-Kurulum
SetupIconFile=..\src\Dinlet\Dinlet.ico
WizardImageFile=buyuk.bmp
WizardSmallImageFile=kucuk.bmp
UninstallDisplayIcon={app}\{#Exe}
UninstallDisplayName={#Ad}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; Açık Dinlet'i aşağıda kendi komutuyla kapatıyoruz; ayarlar ve liste böylece saklanır.
CloseApplications=no
ChangesAssociations=yes
ShowLanguageDialog=no
LanguageDetectionMethod=none

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Messages]
tr.WelcomeLabel1={#Slogan}
tr.WelcomeLabel2=Bu yardımcı, erişilebilir ve sade ses çalar [name/ver] programını bilgisayarınıza kurar.%n%nBaşka bir program kurmanız gerekmez. Önceki bir sürümün üstüne kurarsanız ayarlarınız, çalma listeniz ve yer imleriniz korunur.%n%nDinlet açıksa kurulum sırasında kapatılır.
tr.ReadyLabel2a=Kuruluma başlamak için Kur, seçimlerinizi değiştirmek için Önceki düğmesine basın.
tr.ReadyLabel2b=Kuruluma başlamak için Kur düğmesine basın.
tr.FinishedHeadingLabel=Dinlet kuruldu
tr.FinishedLabelNoIcons={#Slogan}
tr.FinishedLabel={#Slogan}

[InstallDelete]
; Eski sürümden artık kullanılmayan dosya kalmasın.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\tr"
Type: filesandordirs; Name: "{app}\Lisanslar"
; Güncellerken kutunun işareti kaldırıldıysa eski simge de gider.
Type: files; Name: "{autodesktop}\{#Ad}.lnk"; Check: MasaustuSimgesiYok

[Files]
Source: "yayin\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#Ad}"; Filename: "{app}\{#Exe}"; Comment: "{#Slogan}"
Name: "{autodesktop}\{#Ad}"; Filename: "{app}\{#Exe}"; Comment: "{#Slogan}"; Check: MasaustuSimgesi

[Run]
; Gezgin üzerinden açılır: kurulum yönetici izniyle çalışsa da Dinlet olağan haklarla başlar, yoksa sonradan açılan dosyaları alamazdı.
#ifdef Deneme
Filename: "{cmd}"; Parameters: "/c echo acildi> ""{app}\..\acildi.txt"""; Description: "Dinlet'i şimdi aç"; Flags: nowait postinstall skipifsilent runhidden
#else
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#Exe}"""; Description: "Dinlet'i şimdi aç"; Flags: nowait postinstall skipifsilent
#endif

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
const
  KurulumKaydi = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#Kimlik}}_is1';

var
  KipSayfasi, SimgeSayfasi: TWizardPage;
  TumKullanicilar, BuKullanici: TNewRadioButton;
  MasaustuKutusu: TNewCheckBox;
  YenidenBaslatiliyor: Boolean;

// ---- Kimler için ----

function KomutVar(Komut: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Komut) = 0 then
      Result := True;
end;

function KipKomutlaVerilmis(): Boolean;
begin
  Result := KomutVar('/ALLUSERS') or KomutVar('/CURRENTUSER');
end;

// Kurulumu yönetici haklarıyla yeniden başlatır. Hata olursa Hata'ya Windows hata kodu yazılır (1223: izin verilmedi).
// Çalışan kurulum kendi dosyasını doğrudan yükseltilmiş olarak başlatamıyor (Windows "Erişim engellendi" der);
// istek bu yüzden Windows PowerShell üzerinden yapılır, o da olmazsa doğrudan yükseltme denenir.
// /DEVAM: yeni kurulum karşılama sayfasını yeniden göstermez.
function YoneticiOlarakBaslat(Komutlar: String; var Hata: Integer): Boolean;
var
  Kurulum, Komut: String;
  Kod: Integer;
begin
  Hata := 0;
  Result := False;
  Kurulum := ExpandConstant('{srcexe}');
  Komut := Kurulum;
  StringChangeEx(Komut, '''', '''''', True);
  Komut := '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command "try { Start-Process -FilePath ''' + Komut +
    ''' -ArgumentList ''' + Komutlar + ''' -Verb RunAs -ErrorAction Stop } catch { $c = $_.Exception.NativeErrorCode; if ($c -eq 0) { $c = 1 }; exit $c }"';
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Komut, '', SW_HIDE, ewWaitUntilTerminated, Kod) then
  begin
    if Kod = 0 then
    begin
      Result := True;
      Exit;
    end;
    Hata := Kod;
    if Kod = 1223 then
      Exit;
  end;
  Result := ShellExec('runas', Kurulum, Komutlar, '', SW_SHOWNORMAL, ewNoWait, Kod);
  if Result then
    Hata := 0
  else
    Hata := Kod;
end;

function InitializeSetup(): Boolean;
var
  Hata: Integer;
begin
  Result := True;
  // Herkes için kurulmuş Dinlet'i güncellemek de yönetici izni ister; kimler için olduğu yeniden sorulmaz.
  if (not IsAdminInstallMode) and (not WizardSilent) and (not KipKomutlaVerilmis()) and RegKeyExists(HKLM64, KurulumKaydi) then
    Result := not YoneticiOlarakBaslat('/ALLUSERS', Hata);
end;

// ---- Sayfalar ----

function SecimDugmesi(Yazi: String; Ust: Integer): TNewRadioButton;
begin
  Result := TNewRadioButton.Create(KipSayfasi);
  Result.Parent := KipSayfasi.Surface;
  Result.Caption := Yazi;
  Result.Top := ScaleY(Ust);
  Result.Width := KipSayfasi.SurfaceWidth;
  Result.Height := ScaleY(20);
end;

procedure InitializeWizard();
begin
  KipSayfasi := CreateCustomPage(wpWelcome, 'Kurulum türü', 'Dinlet kimler için kurulsun?');
  TumKullanicilar := SecimDugmesi('Tüm kullanıcılar için kur (önerilir, yönetici izni ister)', 8);
  TumKullanicilar.Checked := True;
  TumKullanicilar.TabStop := True;
  BuKullanici := SecimDugmesi('Yalnızca benim için kur', 36);

  SimgeSayfasi := CreateCustomPage(KipSayfasi.ID, 'Masaüstü simgesi', 'Masaüstüne Dinlet simgesi konsun mu?');
  MasaustuKutusu := TNewCheckBox.Create(SimgeSayfasi);
  MasaustuKutusu.Parent := SimgeSayfasi.Surface;
  MasaustuKutusu.Caption := 'Masaüstüne Dinlet simgesi koy';
  MasaustuKutusu.Top := ScaleY(8);
  MasaustuKutusu.Width := SimgeSayfasi.SurfaceWidth;
  MasaustuKutusu.Height := ScaleY(20);
  // Daha önce istenmediyse güncellemede de işaretsiz gelir.
  MasaustuKutusu.Checked := GetPreviousData('MasaustuSimgesi', 'evet') = 'evet';
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = wpWelcome then
    Result := KomutVar('/DEVAM');
  if PageID = KipSayfasi.ID then
    Result := IsAdminInstallMode or KipKomutlaVerilmis() or RegKeyExists(HKCU, KurulumKaydi);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Hata: Integer;
begin
  Result := True;
  // Kur'a basılınca İleri düğmesi kapanır ve adı değişir; odak önceden İptal'e geçer ki ekran okuyucu onu okumasın.
  if CurPageID = wpReady then
    WizardForm.ActiveControl := WizardForm.CancelButton;
  if (CurPageID <> KipSayfasi.ID) or (not TumKullanicilar.Checked) or IsAdminInstallMode or WizardSilent then
    Exit;
  Result := False;
  if YoneticiOlarakBaslat('/ALLUSERS /DEVAM', Hata) then
  begin
    YenidenBaslatiliyor := True; // yönetici haklarıyla açılan kurulum devralır, bu pencere kapanır
    WizardForm.Close;
  end
  else if Hata = 1223 then
    MsgBox('Yönetici izni verilmedi. İzin vermek istemiyorsanız "Yalnızca benim için kur" seçeneğiyle devam edebilirsiniz.', mbInformation, MB_OK)
  else
    MsgBox('Kurulum yönetici izniyle başlatılamadı: ' + SysErrorMessage(Hata) + #13#10#13#10 +
      '"Yalnızca benim için kur" seçeneğiyle devam edebilirsiniz.', mbError, MB_OK);
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if YenidenBaslatiliyor then
    Confirm := False;
end;

procedure RegisterPreviousData(PreviousDataKey: Integer);
begin
  if MasaustuKutusu.Checked then
    SetPreviousData(PreviousDataKey, 'MasaustuSimgesi', 'evet')
  else
    SetPreviousData(PreviousDataKey, 'MasaustuSimgesi', 'hayir');
end;

function MasaustuSimgesi(): Boolean;
begin
  Result := MasaustuKutusu.Checked;
end;

function MasaustuSimgesiYok(): Boolean;
begin
  Result := not MasaustuKutusu.Checked;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  if IsAdminInstallMode then
    Result := 'Dinlet tüm kullanıcılar için kurulacak.'
  else
    Result := 'Dinlet yalnızca sizin için kurulacak.';
  if MasaustuKutusu.Checked then
    Result := Result + NewLine + 'Masaüstüne simge konacak.'
  else
    Result := Result + NewLine + 'Masaüstüne simge konmayacak.';
end;

// Kurulu Dinlet açıksa düzgünce kapatılır; yoksa dosyaları değiştirilemez.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Kod: Integer;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\{#Exe}')) then
    Exec(ExpandConstant('{app}\{#Exe}'), '--kapat', '', SW_HIDE, ewWaitUntilTerminated, Kod);
end;

// ---- Windows işlevleri ----

function SetTimer(Pencere: HWND; Kimlik, Sure, Islev: LongWord): LongWord;
  external 'SetTimer@user32.dll stdcall';
function KillTimer(Pencere: HWND; Kimlik: LongWord): Longint;
  external 'KillTimer@user32.dll stdcall';
function MessageBox(Sahip: HWND; Metin, Baslik: String; Tur: Cardinal): Integer;
  external 'MessageBoxW@user32.dll stdcall';
function GetForegroundWindow(): HWND;
  external 'GetForegroundWindow@user32.dll stdcall';
function GetWindowThreadProcessId(Pencere: HWND; Islem: Longint): Cardinal;
  external 'GetWindowThreadProcessId@user32.dll stdcall';
function GetCurrentThreadId(): Cardinal;
  external 'GetCurrentThreadId@kernel32.dll stdcall';
function AttachThreadInput(Baglanan, Baglanilan: Cardinal; Bagla: Longint): Longint;
  external 'AttachThreadInput@user32.dll stdcall';
function SetForegroundWindow(Pencere: HWND): Longint;
  external 'SetForegroundWindow@user32.dll stdcall';
function BringWindowToTop(Pencere: HWND): Longint;
  external 'BringWindowToTop@user32.dll stdcall';
function GetFocus(): HWND;
  external 'GetFocus@user32.dll stdcall';
function SetFocus(Pencere: HWND): HWND;
  external 'SetFocus@user32.dll stdcall';
function GetDlgItem(Pencere: HWND; Kimlik: Integer): HWND;
  external 'GetDlgItem@user32.dll stdcall';

// ---- Son sayfanın okunması ----

var
  Gecici: TSetupForm;
  GeciciZamanlayici: LongWord;

procedure GeciciKapat(Pencere: HWND; Ileti: LongWord; Kimlik: LongWord; Zaman: LongWord);
begin
  KillTimer(0, GeciciZamanlayici);
  Gecici.Close;
end;

// Son sayfada ekran okuyucu yalnızca odaktaki öğeyi okuyordu. Görünmez bir pencere bir an açılıp kapanır; yardımcıya
// dönülünce ekran okuyucu önce sayfanın metnini, sonra odağı okur (başka bir programım kurulumundaki çözüm).
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = KipSayfasi.ID then
  begin
    if BuKullanici.Checked then
      WizardForm.ActiveControl := BuKullanici
    else
      WizardForm.ActiveControl := TumKullanicilar;
  end;
  if CurPageID = SimgeSayfasi.ID then
    WizardForm.ActiveControl := MasaustuKutusu;
  if (CurPageID <> wpFinished) or WizardSilent then
    Exit;
  WizardForm.RunList.BringToFront;
  Gecici := CreateCustomForm(1, 1, False, False);
  Gecici.BorderStyle := bsNone;
  Gecici.Caption := #$200B;
  Gecici.Position := poDesigned;
  Gecici.Left := -100;
  Gecici.Top := -100;
  GeciciZamanlayici := SetTimer(0, 0, 150, CreateCallback(@GeciciKapat));
  Gecici.ShowModal();
  Gecici.Free();
end;

// ---- Kaldırma ----

const
  SoruBasligi = 'Dinlet''i kaldır';

var
  SoruZamanlayici: LongWord;

// Soru öne geldiği halde hiçbir düğmesinde odak olmayabiliyordu; odak Evet'e verilir.
procedure SoruOdagi(Pencere: HWND; Ileti: LongWord; Kimlik: LongWord; Zaman: LongWord);
var
  Kutu, Evet: HWND;
begin
  Kutu := FindWindowByWindowName(SoruBasligi);
  if Kutu = 0 then
    Exit;
  KillTimer(0, SoruZamanlayici);
  SetForegroundWindow(Kutu);
  Evet := GetDlgItem(Kutu, 6); // IDYES
  if (Evet <> 0) and (GetFocus() <> Evet) then
    SetFocus(Evet);
end;

// Yönetici haklı kaldırma ayrı bir süreçte sürer ve Windows onun penceresini öne almaz; o an öndeki pencerenin
// iş parçacığına kısa süre bağlanınca alınabiliyor.
procedure OneGetir(Pencere: HWND);
var
  On: HWND;
  OnIs, Biz: Cardinal;
begin
  On := GetForegroundWindow();
  if On = Pencere then
    Exit;
  OnIs := GetWindowThreadProcessId(On, 0);
  Biz := GetCurrentThreadId();
  if (OnIs <> 0) and (OnIs <> Biz) then
    AttachThreadInput(Biz, OnIs, 1);
  BringWindowToTop(Pencere);
  SetForegroundWindow(Pencere);
  if (OnIs <> 0) and (OnIs <> Biz) then
    AttachThreadInput(Biz, OnIs, 0);
end;

// İzleri programın kendisi siler: hangi kayıtları yazdığını en iyi o bilir (Removal.cs).
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Komut: String;
  Kod: Integer;
  Silinsin: Boolean;
begin
  if CurUninstallStep <> usUninstall then
    Exit;
  Silinsin := True;
  if not UninstallSilent then
  begin
    OneGetir(UninstallProgressForm.Handle);
    SoruZamanlayici := SetTimer(0, 0, 100, CreateCallback(@SoruOdagi));
    // MB_YESNO 4, MB_ICONQUESTION 0x20, MB_SETFOREGROUND 0x10000, MB_TOPMOST 0x40000; ilk düğme Evet varsayılandır. IDYES 6.
    Silinsin := MessageBox(UninstallProgressForm.Handle,
      'Dinlet ayarlarınız, çalma listeniz ve yer imleriniz de silinsin mi?' + #13#10#13#10 +
      'Dinlet''i yeniden kurmayı düşünüyor ve bunları saklamak istiyorsanız Hayır deyin. Ses dosyalarınıza ve yayın kayıtlarınıza dokunulmaz.',
      SoruBasligi, $4 or $20 or $10000 or $40000) = 6;
    KillTimer(0, SoruZamanlayici);
  end;
  Komut := '--kaldir';
  if Silinsin then
    Komut := Komut + ' --ayarlar';
  if IsAdminInstallMode then
    Komut := Komut + ' --tum';
  Exec(ExpandConstant('{app}\{#Exe}'), Komut, '', SW_HIDE, ewWaitUntilTerminated, Kod);
end;
