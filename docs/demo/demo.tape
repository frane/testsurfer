# testsurfer demo: an unchanged Playwright project, installed and run
# from nothing. render.sh copies docs/demo/project to __DIR__ and gives
# the shell a fresh HOME, so the vibesurfer download is part of the run.
#
# Output: docs/demo/demo.gif and docs/demo/demo.mp4.

Output docs/demo/demo.gif
Output docs/demo/demo.mp4

Set Shell "bash"
Set FontSize 16
Set Width 1100
Set Height 640
Set Padding 20
Set TypingSpeed 40ms
Set Theme "Dracula"
Env HOME "__HOME__"
Env PATH "__NODE_DIR__:/usr/bin:/bin"
Env PS1 "> "
Env npm_config_update_notifier "false"
Env npm_config_fund "false"

Hide
Type "cd __DIR__ && clear"
Enter
Show

Type "# A Playwright project: spec and config, unchanged"
Enter
Type "head -6 tests/todo.spec.ts"
Enter
Sleep 2500ms

Type "# Install testsurfer. No browser download."
Enter
Type "npm i -D testsurfer"
Enter
Wait
Sleep 800ms

Type "npx testsurfer test"
Enter
Wait@60s
Sleep 2500ms

Type "# Everything it installed, the vibesurfer daemon included"
Enter
Type "du -sh node_modules ~/.vibesurfer"
Enter
Wait
Sleep 2000ms

# Measured on the same Mac, same project: npm i @playwright/test plus
# npx playwright install webkit.
Type "# Playwright WebKit, same project: 342 MB, 19 s to install"
Enter
Sleep 3500ms
