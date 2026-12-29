const
  UpdateTaskNamePrefix = '{#ProgId}.UpdateCheck.';
  UpdateTaskValue = 'BackgroundUpdateTask';
  TaskTriggerDaily = 2;
  TaskTriggerLogon = 9;
  TaskActionExec = 0;
  TaskLogonInteractiveToken = 3;
  TaskRunLevelLUA = 0;
  TaskIgnoreNewInstance = 2;

function IsCurrentUserInstall(): Boolean;
begin
  Result := not IsAdminInstallMode();
end;

function MatchesCurrentUserRegistration(): Boolean;
var
  RegisteredExe, InstalledExe: String;
begin
  InstalledExe := ExpandConstant('{app}\{#AppExe}');
  if RegQueryStringValue(HKLM, '{#AppPathsKey}', '', RegisteredExe) and
    (CompareText(RegisteredExe, InstalledExe) = 0) then
  begin
    Result := False;
    Exit;
  end;
  Result := RegQueryStringValue(HKCU, '{#AppPathsKey}', '', RegisteredExe) and
    (CompareText(RegisteredExe, InstalledExe) = 0);
end;

function TaskScheduler(): Variant;
begin
  Result := CreateOleObject('Schedule.Service');
  Result.Connect();
end;

function SavedUpdateTaskName(): String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, '{#ProductRegistryKey}', UpdateTaskValue, Result) then
    if (Pos(UpdateTaskNamePrefix, Result) <> 1) or (Length(Result) <> Length(UpdateTaskNamePrefix) + 24) then
      Result := '';
end;

procedure RegisterUpdateTask();
var
  Scheduler, Folder, Definition, Registration, Principal, Settings, Trigger, Repetition, Action, Network, XmlDocument: Variant;
  UserId, TaskName, AppDirectory, XmlPath, SchedulerPath: String;
  ExitCode: Integer;
begin
  Network := CreateOleObject('WScript.Network');
  UserId := Network.UserDomain + '\' + Network.UserName;
  TaskName := SavedUpdateTaskName();
  if TaskName = '' then
    TaskName := UpdateTaskNamePrefix + Copy(GetSHA256OfUnicodeString(Lowercase(UserId)), 1, 24);
  AppDirectory := ExpandConstant('{app}');

  Scheduler := TaskScheduler();
  Folder := Scheduler.GetFolder('\');
  Definition := Scheduler.NewTask(0);
  Registration := Definition.RegistrationInfo;
  Registration.Description := '{#ProductName} checks GitHub for new releases.';
  Registration.Author := '{#Publisher}';
  Principal := Definition.Principal;
  Principal.UserId := UserId;
  Principal.LogonType := TaskLogonInteractiveToken;
  Principal.RunLevel := TaskRunLevelLUA;
  Settings := Definition.Settings;
  Settings.ExecutionTimeLimit := 'PT2M';
  Settings.MultipleInstances := TaskIgnoreNewInstance;
  Settings.DisallowStartIfOnBatteries := False;
  Settings.StopIfGoingOnBatteries := False;
  Settings.StartWhenAvailable := True;
  Settings.RunOnlyIfNetworkAvailable := True;

  Trigger := Definition.Triggers.Create(TaskTriggerDaily);
  Trigger.StartBoundary := GetDateTimeString('yyyy-mm-dd', '-', ':') + 'T12:00:00';
  Trigger.DaysInterval := 1;
  Trigger.RandomDelay := 'PT30M';
  Repetition := Trigger.Repetition;
  Repetition.Interval := 'PT12H';
  Repetition.Duration := 'P1D';

  Trigger := Definition.Triggers.Create(TaskTriggerLogon);
  Trigger.UserId := UserId;
  Trigger.Delay := 'PT5M';

  Action := Definition.Actions.Create(TaskActionExec);
  Action.Path := AppDirectory + '\{#AppExe}';
  Action.Arguments := '--check-updates-background';
  Action.WorkingDirectory := AppDirectory;

  XmlPath := ExpandConstant('{tmp}\ArchiveManagerUpdateTask.xml');
  SchedulerPath := ExpandConstant('{sys}\schtasks.exe');
  XmlDocument := CreateOleObject('MSXML2.DOMDocument.6.0');
  if not XmlDocument.LoadXml(Definition.XmlText) then
    RaiseException('Could not prepare the Task Scheduler definition.');
  XmlDocument.Save(XmlPath);
  try
    if not ExecAndLogOutput(SchedulerPath, '/Create /TN "' + TaskName + '" /XML "' + XmlPath + '" /F',
      AppDirectory, SW_HIDE, ewWaitUntilTerminated, ExitCode, nil) then
      RaiseException('Could not start Task Scheduler: ' + SysErrorMessage(ExitCode));
    if ExitCode <> 0 then
      RaiseException(Format('Task Scheduler returned exit code %d.', [ExitCode]));
  finally
    DeleteFile(XmlPath);
  end;
  if not RegWriteStringValue(HKCU, '{#ProductRegistryKey}', UpdateTaskValue, TaskName) then
  begin
    Folder.DeleteTask(TaskName, 0);
    RaiseException('Could not save the current user''s background update setting.');
  end;
  Log('Configured scheduled GitHub update checks for the current user.');
end;

procedure RemoveUpdateTask();
var
  Scheduler, Folder, Tasks, Task: Variant;
  TaskName: String;
  Index: Integer;
begin
  TaskName := SavedUpdateTaskName();
  if TaskName = '' then
    Exit;
  Scheduler := TaskScheduler();
  Folder := Scheduler.GetFolder('\');
  Tasks := Folder.GetTasks(0);
  for Index := 1 to Tasks.Count do
  begin
    Task := Tasks.Item(Index);
    if Task.Name = TaskName then
    begin
      Folder.DeleteTask(TaskName, 0);
      Break;
    end;
  end;
  RegDeleteValue(HKCU, '{#ProductRegistryKey}', UpdateTaskValue);
  RegDeleteKeyIfEmpty(HKCU, '{#ProductRegistryKey}');
  Log('Removed scheduled GitHub update checks for the current user.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Detail: String;
begin
  if (CurStep <> ssPostInstall) or not IsCurrentUserInstall() then
    Exit;
  try
    if WizardIsTaskSelected('backgroundupdates') then
      RegisterUpdateTask()
    else
      RemoveUpdateTask();
  except
    Detail := GetExceptionMessage();
    Log('Could not configure scheduled GitHub update checks: ' + Detail);
    if not WizardSilent then
      MsgBox('Windows could not configure the background update check. ' +
        'You can still check for updates from the Help menu. ' + Detail, mbInformation, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and MatchesCurrentUserRegistration() then
    try
      RemoveUpdateTask();
    except
      Log('Could not remove the background update task: ' + GetExceptionMessage());
      if not UninstallSilent then
        MsgBox('Windows could not remove the background update task. Disable it in Task Scheduler.', mbInformation, MB_OK);
    end;
end;
