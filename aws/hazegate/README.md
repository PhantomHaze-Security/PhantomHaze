# HazeGate on AWS

The stack creates an API Gateway HTTP API, a Node.js Lambda function, a DynamoDB quota table and a Secrets Manager bearer token in the selected Region. The Lambda role can read and conditionally replace individual items in the quota table. The function uses HazeGate v1 for pages, resources, redirects and cookies. It checks resolved addresses before connecting and on each bundled-resource redirect.

## Use the built-in gateway

Select **Settings → General → Web View protocol → HazeGate**. The app includes the Sydney gateway URL and its bearer token. Every copy can use the gateway, and the AWS project that hosts it pays for that usage.

## Page-load quotas

The gateway admits 10 page requests per rolling 3 minutes and 80 per rolling 3 hours. The quota key is a keyed hash of the client address supplied by API Gateway. DynamoDB holds recent load timestamps and short-lived proofs used to follow redirects. Records have a three-hour expiry and each lookup discards expired loads. The quota table contains no page addresses, cookies or form data.

Resource requests and service status checks do not consume a page load. A page redirect includes a one-use `continuation` to send on the next page request. The gateway checks its destination and method before counting it as part of the original navigation. A full window returns HTTP 429, a `Retry-After` header and both window counts in `quota.short` and `quota.long`. Each window reports `used` and milliseconds until its next expiry in `nextMs`.

Updating the SAM stack activates gateway enforcement. The desktop build also enforces the rolling limits against older deployments.

## Deploy your own gateway in Sydney

With the AWS CLI and AWS SAM CLI installed, sign in to the intended project. Run these commands from this directory with deployment permissions for CloudFormation, SAM artifacts in S3, Lambda, IAM, API Gateway and Secrets Manager.

```sh
aws login --profile hazegate-cloud-compute --region ap-southeast-2
sam deploy --template-file template.yaml --stack-name hazegate --resolve-s3 --capabilities CAPABILITY_IAM --region ap-southeast-2 --profile hazegate-cloud-compute
```

The stack outputs the endpoint and the ARN of the generated client token. API Gateway, Lambda and the pay-per-request DynamoDB table charge for usage. Secrets Manager charges for the stored secret.

## Override the built-in gateway

On Windows, a project operator can use the AWS CLI from PowerShell to configure the current Windows user. The profile must be signed in on that computer. Run with access to the stack outputs and the secret.

```powershell
$target = @('--region', 'ap-southeast-2', '--profile', 'hazegate-cloud-compute')
$outputs = aws cloudformation describe-stacks --stack-name hazegate --query 'Stacks[0].Outputs' --output json @target | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'Could not read the HazeGate stack.' }
$endpoint = ($outputs | Where-Object OutputKey -eq 'Endpoint').OutputValue
$secretArn = ($outputs | Where-Object OutputKey -eq 'ClientTokenArn').OutputValue
$token = aws secretsmanager get-secret-value --secret-id $secretArn --query SecretString --output text @target
if ($LASTEXITCODE -ne 0) { throw 'Could not read the HazeGate token.' }
$headers = @{ Authorization = "Bearer $token" }
$status = Invoke-RestMethod -Uri $endpoint -Headers $headers
if ($status.service -ne 'HazeGate' -or $status.protocol -ne 1) { throw 'Unexpected HazeGate status.' }
[Environment]::SetEnvironmentVariable('HAZEGATE_ENDPOINT', $endpoint, 'User')
[Environment]::SetEnvironmentVariable('HAZEGATE_TOKEN', $token, 'User')
```

Restart PhantomHaze from the Windows Start menu and select **Settings → General → Web View protocol → HazeGate**. Set both variables on each client that should use your custom gateway. Distribute the token privately. It grants access to the fetcher and its usage charges. AWS project credentials are only required for deployment and reading the secret.

## Verify the fetch path

In the same PowerShell session, this checks that API Gateway and Lambda can fetch a public page end to end.

```powershell
$page = Invoke-RestMethod -Method Post -Uri $endpoint -Headers $headers -ContentType 'application/json' -Body '{"v":1,"mode":"page","url":"https://example.com/","bundle":true}'
if ($page.status -ne 200 -or $page.text -notmatch 'Example Domain') { throw 'HazeGate page check failed.' }
```

To run the offline protocol and adapter tests, use Node.js 22 or newer and run `node --test` from this directory. The Lambda adapter uses the DynamoDB client included in the Node.js Lambda runtime. [AWS runtime documentation](https://docs.aws.amazon.com/lambda/latest/dg/lambda-nodejs.html)

The client caps uploads at 4 MiB of protocol JSON. Lambda also enforces a 6 MiB limit on its serialized synchronous request and response envelopes. HazeGate compresses larger replies when the client accepts gzip. If a page bundle exceeds the response limit, PhantomHaze retrieves its resources individually. A single resource that still exceeds the limit returns HTTP 413. Slow requests can time out at the gateway.
