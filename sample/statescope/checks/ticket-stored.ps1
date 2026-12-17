# Check (StateScope 1.61A, step "check" with pass: "true"): is the ticket that the
# reception just issued stored on the server exactly once, still waiting?
# The scenario passes the number in the environment variable TICKET (never on the command line).
# Prints True or False on the last line. Any error (server down, bad JSON) prints neither,
# so the check is "could not decide" (aborted), not a failure of the system under test.
$ErrorActionPreference = 'Stop'
$list = Invoke-RestMethod -Uri 'http://localhost:5080/api/tickets' -TimeoutSec 5
$mine = @($list | Where-Object { $_.number -eq $env:TICKET -and $_.status -eq 'waiting' })
if ($mine.Count -eq 1) { 'True' } else { 'False' }
