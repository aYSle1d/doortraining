@echo off
title DoorTraining Dedicated Server (Deadworks)
cd /d "D:\Steam\steamapps\common\Deadlock\game\bin\win64"
echo Starting Deadworks server on port 27067 (map: dl_midtown)...
echo In Deadlock console (F7) type: connect 127.0.0.1:27067
echo.
deadworks.exe -dedicated -console -dev -insecure -allow_no_lobby_connect -usercon +sv_hibernate_when_empty 0 +net_limit_sv_message_process_time_ms_drop_burst 5000 +net_limit_sv_message_process_time_ms_drop_rate 5000 +tv_citadel_auto_record 0 +spec_replay_enable 0 +tv_enable 0 +citadel_upload_replay_enabled 0 +hostport 27067 +map dl_midtown
pause
