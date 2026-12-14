var
  Memory: TStringList;

function ReadSetting(const Key, Name: String; var Value: String): Boolean;
var
  I: Integer;
begin
  I := Memory.IndexOf(Key + '|' + Name);
  Value := '';
  if I >= 0 then Value := Memory[I+1];
  Result := Value <> '';
end;

function WriteSetting(const Key, Name, Value: String): Boolean;
var
  I: Integer;
begin
  I := Memory.IndexOf(Key + '|' + Name);
  if I < 0 then begin
    I := Memory.Add(Key + '|' + Name);
    Memory.Add('');
  end;
  Memory[I+1] := Value;
  Result := True;
end;

function RemoveSetting(const Key, Name: String): Boolean;
begin
  Result := WriteSetting(Key, Name, '');
end;

function HasRunValue: Boolean;
var
  V: String;
begin
  Result := ReadSetting(RunKey, Entry, V);
end;
