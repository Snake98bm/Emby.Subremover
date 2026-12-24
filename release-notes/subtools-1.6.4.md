# SubTools 1.6.4

## Slow timing checks no longer hold up the video check

Checking a subtitle's timing reads the video's sound, which can take from half an hour to two hours per video on a busy NAS. With steps side by side, those reads could take up every place under **Heavy NAS jobs at once**, and the next video that needed one then held up the check of all the videos after it.

Timing checks now leave one place free while videos are being checked, when that setting is 2 or more. Once every video is checked, they use all of them.
