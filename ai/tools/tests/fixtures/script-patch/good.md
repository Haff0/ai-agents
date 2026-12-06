Here is the patch.

```powershell
Edit-PatchFile -Path 'src/Calc.cs' -Old 'return a + b;' -New 'return a + b + 1;'
Edit-PatchFile -Path src/Calc.cs -Old @'
    // TODO
'@ -New @'
    // done
    // second line
'@
New-PatchFile -Path 'src/New.txt' -Content 'hello'
Set-PatchFile -Path 'docs/readme.txt' -Content 'rewritten'
Remove-PatchFile -Path 'old.txt'
```
